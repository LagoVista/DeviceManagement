using LagoVista.AspNetCore.Identity.Managers;
using LagoVista.Core.Models;
using LagoVista.Core.Validation;
using LagoVista.IoT.DeviceManagement.Core;
using LagoVista.IoT.DeviceManagement.Core.Managers;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.IoT.DeviceManagement.Core.Interfaces;
using LagoVista.IoT.DeviceManagement.Rest.Controllers;
using LagoVista.IoT.DeviceAdmin.Interfaces.Repos;
using LagoVista.IoT.Logging.Loggers;
using LagoVista.UserAdmin.Interfaces.Managers;
using LagoVista.UserAdmin.Interfaces.Repos.Account;
using LagoVista.UserAdmin.Models.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Provisioning.Tests
{
    [TestClass]
    public class DeviceOwnerAuthenticationTests
    {
        private sealed class Clock : TimeProvider
        {
            internal DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
            public override DateTimeOffset GetUtcNow() => Now;
        }

        private static string Id() => Guid.NewGuid().ToString("N").ToUpperInvariant();
        private static DeviceOwnerSession Scope() => new(Id(), Id(), Id(), Id(), "serial", Id(), true);

        [TestMethod]
        public void ChallengeBindsPhoneSessionAndExpires()
        {
            var clock = new Clock();
            var store = new DeviceOwnerSmsChallenges(clock);
            var session = Scope();
            Assert.IsTrue(store.TryIssue(session, "555-123-4567", out var token, out var code));
            Assert.AreEqual(64, token.Length);
            Assert.AreEqual(6, code.Length);
            Assert.IsFalse(store.TryConsume(token, session with { DeviceId = Id() }, "5551234567", code));
            Assert.IsFalse(store.TryConsume(token, session, "5551234568", code));
            Assert.IsFalse(store.TryConsume(token, session with { ActorId = Id() }, "5551234567", code));
            clock.Now = clock.Now.AddMinutes(5);
            Assert.IsFalse(store.TryConsume(token, session, "5551234567", code));
        }

        [TestMethod]
        public async Task ChallengeCanBeConsumedExactlyOnceAcrossConcurrentAttempts()
        {
            var store = new DeviceOwnerSmsChallenges(new Clock());
            var session = Scope();
            Assert.IsTrue(store.TryIssue(session, "5551234567", out var token, out var code));
            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
                Task.Run(() => store.TryConsume(token, session, "5551234567", code))));
            Assert.AreEqual(1, results.Count(x => x));
        }

        [TestMethod]
        public void ChallengeLimitsAttemptsAndResendsAndCancelsFailedDelivery()
        {
            var clock = new Clock();
            var store = new DeviceOwnerSmsChallenges(clock);
            var session = Scope();
            Assert.IsTrue(store.TryIssue(session, "5551234567", out var token, out var code));
            Assert.IsFalse(store.TryIssue(session, "5551234568", out _, out _));
            Assert.IsFalse(store.TryIssue(Scope(), "5551234567", out _, out _));
            var wrong = code == "000000" ? "111111" : "000000";
            for (var i = 0; i < 5; i++) Assert.IsFalse(store.TryConsume(token, session, "5551234567", wrong));
            Assert.IsFalse(store.TryConsume(token, session, "5551234567", code));
            clock.Now = clock.Now.AddSeconds(31);
            Assert.IsTrue(store.TryIssue(session, "5551234567", out var next, out var nextCode));
            store.Cancel(next);
            Assert.IsFalse(store.TryConsume(next, session, "5551234567", nextCode));
            Assert.IsFalse(store.TryIssue(Scope(), "not-a-phone", out _, out _));
        }

        private static ClaimsPrincipal Principal(DeviceOwnerSession session, bool authenticated = true)
            => new(new ClaimsIdentity(new[]
            {
                new Claim(ClaimsFactory.Logintype, nameof(DeviceOwnerUser)),
                new Claim(ClaimsFactory.Anonymous, session.Anonymous.ToString()),
                new Claim(ClaimsFactory.CurrentUserId, session.ActorId),
                new Claim(ClaimsFactory.CurrentOrgId, session.OrganizationId),
                new Claim(ClaimsFactory.CurrentOrgName, "Organization"),
                new Claim(ClaimsFactory.DeviceRepoId, session.RepositoryId),
                new Claim(ClaimsFactory.DeviceRepoName, "Repository"),
                new Claim(ClaimsFactory.DeviceUniqueId, session.DeviceId),
                new Claim(ClaimsFactory.DeviceId, session.DeviceSerial),
                new Claim(ClaimsFactory.DeviceName, "Device"),
                new Claim(ClaimsFactory.DeviceConfigId, session.ConfigurationId),
                new Claim(ClaimsFactory.DeviceConfigName, "Config"),
                new Claim(ClaimTypes.GivenName, "Test"),
                new Claim(ClaimTypes.Surname, "Owner")
            }, authenticated ? "test" : null));

        private sealed class Fixture
        {
            internal DeviceOwnerSession Session = Scope();
            internal readonly Mock<IDeviceRepositoryManager> Repos = new();
            internal readonly Mock<IDeviceManager> Devices = new();
            internal readonly Mock<IDeviceOwnerRepo> Owners = new();
            internal readonly Mock<IDeviceOwnerManager> OwnerManager = new();
            internal readonly Mock<ISmsSender> Sms = new();
            internal readonly Mock<IDeviceConfigHelper> Config = new();
            internal readonly Mock<UserManager<AppUser>> Users = new(Mock.Of<IUserStore<AppUser>>(), null, null, null, null, null, null, null, null);
            internal readonly Mock<SignInManager<AppUser>> SignIn;
            internal DeviceRepository Repo;
            internal Device Device;
            internal DeviceOwnerUser Owner;
            internal AppUser SignedIn;
            internal Fixture(bool anonymous = true)
            {
                Session = Session with { Anonymous = anonymous };
                var org = EntityHeader.Create(Session.OrganizationId, "Organization");
                Repo = new DeviceRepository { Id = Session.RepositoryId, Name = "Repository", OwnerOrganization = org };
                Device = new Device { Id = Session.DeviceId, DeviceId = Session.DeviceSerial, Name = "Device",
                    OwnerOrganization = org, DeviceRepository = Repo.ToEntityHeader(),
                    DeviceConfiguration = EntityHeader.Create(Session.ConfigurationId, "Config") };
                Owner = new DeviceOwnerUser { Id = Session.ActorId, Name = "Owner", IsAnonymous = false,
                    PhoneNumber = "5551234567", UserName = "owner", OwnerOrganization = org, PasswordHash = "synthetic-hash" };
                if (!anonymous) BindOwner(Owner);
                Repos.Setup(x => x.GetDeviceRepositoryForDeviceUserAsync(Session.RepositoryId, null, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(Repo);
                Repos.Setup(x => x.GetDeviceRepositoryWithSecretsAsync(Session.RepositoryId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), "1234", false)).ReturnsAsync(Repo);
                Devices.Setup(x => x.GetDeviceByIdAsync(Repo, Session.DeviceId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), false)).ReturnsAsync(InvokeResult<Device>.Create(Device));
                Devices.Setup(x => x.GetDeviceByIdWithPinAsync(Repo, Session.DeviceId, "1234", It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), false)).ReturnsAsync(InvokeResult<Device>.Create(Device));
                Config.Setup(x => x.GetHomePagesAsync(Session.ConfigurationId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(new HomePages());
                SignIn = new Mock<SignInManager<AppUser>>(Users.Object, Mock.Of<IHttpContextAccessor>(),
                    Mock.Of<IUserClaimsPrincipalFactory<AppUser>>(), Options.Create(new IdentityOptions()),
                    Mock.Of<ILogger<SignInManager<AppUser>>>(), Mock.Of<IAuthenticationSchemeProvider>(), Mock.Of<IUserConfirmation<AppUser>>());
                SignIn.Setup(x => x.SignInAsync(It.IsAny<AppUser>(), It.IsAny<bool>(), It.IsAny<string>()))
                    .Callback<AppUser, bool, string>((user, persistent, method) => SignedIn = user).Returns(Task.CompletedTask);
                SignIn.Setup(x => x.SignOutAsync()).Returns(Task.CompletedTask);
            }

            internal void BindOwner(DeviceOwnerUser owner)
            {
                Device.DeviceOwner = owner.ToEntityHeader();
                owner.Devices.Add(new DeviceOwnerDevices { Device = Device.ToEntityHeader(), DeviceRepository = Repo.ToEntityHeader() });
                Owners.Setup(x => x.FindByIdAsync(owner.Id)).ReturnsAsync(owner);
            }

            internal OwnedDeviceLoginController Login()
                => new OwnedDeviceLoginController(Repos.Object, Sms.Object, Config.Object, Owners.Object, Mock.Of<IAdminLogger>(), Devices.Object, SignIn.Object)
                { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(Session) } } };

            internal OwnedDeviceController Controller()
                => new OwnedDeviceController(Repos.Object, Sms.Object, Owners.Object, Devices.Object, OwnerManager.Object,
                    Mock.Of<IRemoteConfigurationManager>(), Config.Object, Mock.Of<IAdminLogger>(), Mock.Of<IDeviceTypeRepo>(), SignIn.Object)
                { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(Session) } } };

            internal void AssertNoSignIn() =>
                SignIn.Verify(x => x.SignInAsync(It.IsAny<AppUser>(), It.IsAny<bool>(), It.IsAny<string>()), Times.Never);
        }

        [TestMethod]
        public void ClaimReaderDeniesUnauthenticatedAndAmbiguousSessions()
        {
            var session = Scope();
            Assert.IsNull(DeviceOwnerSession.Read(Principal(session, false)));
            var principal = Principal(session);
            ((ClaimsIdentity)principal.Identity).AddClaim(new Claim(ClaimsFactory.DeviceRepoId, Id()));
            Assert.IsNull(DeviceOwnerSession.Read(principal));
            Assert.AreEqual(session, DeviceOwnerSession.Read(Principal(session)));
        }

        [TestMethod]
        public async Task PinSignInUsesPersistedOwnerIdentityAndSafeResponse()
        {
            var f = new Fixture(false);
            var result = await f.Login().GetDeviceUserAsync(f.Session.OrganizationId, f.Session.RepositoryId, f.Session.DeviceId, "1234");
            Assert.IsTrue(result.Successful, result.ErrorMessage);
            Assert.AreEqual(f.Owner.Id.ToString(), f.SignedIn.Id.ToString());
            Assert.IsFalse(f.SignedIn.IsAnonymous);
            Assert.IsNull(result.Result.PasswordHash);
            Assert.AreEqual("synthetic-hash", f.Owner.PasswordHash);
        }

        [TestMethod]
        public async Task UnownedPinSessionIsExplicitlyAnonymousWithMatchingIdentity()
        {
            var f = new Fixture();
            var result = await f.Login().GetDeviceUserAsync(f.Session.OrganizationId, f.Session.RepositoryId, f.Session.DeviceId, "1234");
            Assert.IsTrue(result.Successful, result.ErrorMessage);
            Assert.IsTrue(f.SignedIn.IsAnonymous);
            Assert.AreEqual(result.Result.Id.ToString(), f.SignedIn.Id.ToString());
            Assert.AreEqual(f.Session.DeviceId, f.SignedIn.CurrentDevice.Id);
        }

        [TestMethod]
        public async Task PinSignInRejectsForeignOrMissingPersistedAssociation()
        {
            var f = new Fixture(false);
            f.Owner.OwnerOrganization = EntityHeader.Create(Id(), "Foreign");
            Assert.IsFalse((await f.Login().GetDeviceUserAsync(f.Session.OrganizationId, f.Session.RepositoryId, f.Session.DeviceId, "1234")).Successful);
            f.Owner.OwnerOrganization = f.Repo.OwnerOrganization;
            f.Owner.Devices.Clear();
            Assert.IsFalse((await f.Login().GetDeviceUserAsync(f.Session.OrganizationId, f.Session.RepositoryId, f.Session.DeviceId, "1234")).Successful);
            f.AssertNoSignIn();
        }

        [TestMethod]
        public async Task StaleOwnerAndAnonymousSessionAfterAssignmentCannotExecuteActions()
        {
            foreach (var anonymous in new[] { false, true })
            {
                var f = new Fixture(anonymous);
                f.Device.DeviceOwner = EntityHeader.Create(Id(), "Different owner");
                var controller = f.Controller();
                var action = new ActionContext(controller.HttpContext, new RouteData(), new ActionDescriptor());
                var filters = new List<IFilterMetadata>();
                var context = new ActionExecutingContext(action, filters, new Dictionary<string, object>(), controller);
                var invoked = false;
                await controller.OnActionExecutionAsync(context, () =>
                {
                    invoked = true;
                    return Task.FromResult(new ActionExecutedContext(action, filters, controller));
                });
                Assert.IsFalse(invoked);
                Assert.AreEqual(403, ((JsonResult)context.Result).StatusCode);
                f.OwnerManager.VerifyNoOtherCalls();
            }
        }

        [TestMethod]
        public async Task AnonymousPinSessionCannotAssociateWithoutVerifiedPhone()
        {
            var f = new Fixture();
            Assert.IsFalse((await f.Controller().AssociateCurrentDevicWithUser(true)).Successful);
            f.OwnerManager.VerifyNoOtherCalls();
        }

        [TestMethod]
        public async Task SmsLoginFailureDoesNotSignInAndConsumesChallenge()
        {
            var f = new Fixture();
            var phone = "1555" + Random.Shared.Next(1000000, 9999999).ToString();
            var owner = new DeviceOwnerUser { Id = Id(), IsAnonymous = false, PhoneNumber = phone, OwnerOrganization = f.Repo.OwnerOrganization };
            f.OwnerManager.Setup(x => x.GetOwnerByPhoneAsync(phone, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(InvokeResult<DeviceOwnerUser>.Create(owner));
            f.OwnerManager.Setup(x => x.AssignOwnerToDeviceAsync(f.Repo, f.Session.DeviceId, owner.Id, true, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(InvokeResult.FromError("Synthetic failure"));
            Assert.IsTrue(DeviceOwnerSmsChallenges.Shared.TryIssue(f.Session, phone, out var token, out var code));
            var controller = f.Controller();
            controller.Request.Headers.Cookie = DeviceOwnerSmsChallenges.CookieName + "=" + token;
            Assert.IsFalse((await controller.LoginExistingAccount(phone, code)).Successful);
            f.AssertNoSignIn();
            Assert.IsFalse(DeviceOwnerSmsChallenges.Shared.TryConsume(token, f.Session, phone, code));
        }

        [TestMethod]
        public async Task SmsLoginSignsInOnlyAfterPersistedOwnershipAssignment()
        {
            var f = new Fixture();
            var phone = "1556" + Random.Shared.Next(1000000, 9999999).ToString();
            var owner = new DeviceOwnerUser { Id = Id(), IsAnonymous = false, PhoneNumber = phone, OwnerOrganization = f.Repo.OwnerOrganization };
            f.OwnerManager.Setup(x => x.GetOwnerByPhoneAsync(phone, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(InvokeResult<DeviceOwnerUser>.Create(owner));
            f.OwnerManager.Setup(x => x.AssignOwnerToDeviceAsync(f.Repo, f.Session.DeviceId, owner.Id, true, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()))
                .Callback(() => { f.AssertNoSignIn(); f.BindOwner(owner); }).ReturnsAsync(InvokeResult.Success);
            Assert.IsTrue(DeviceOwnerSmsChallenges.Shared.TryIssue(f.Session, phone, out var token, out var code));
            var controller = f.Controller();
            controller.Request.Headers.Cookie = DeviceOwnerSmsChallenges.CookieName + "=" + token;
            var result = await controller.LoginExistingAccount(phone, code);
            Assert.IsTrue(result.Successful, result.ErrorMessage);
            Assert.AreEqual(owner.Id.ToString(), f.SignedIn.Id.ToString());
        }
    }
}
