using LagoVista.AspNetCore.Identity.Managers;
using LagoVista.Core;
using LagoVista.Core.Interfaces;
using LagoVista.Core.Models;
using LagoVista.Core.Validation;
using LagoVista.IoT.DeviceManagement.Core;
using LagoVista.IoT.DeviceManagement.Core.Managers;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.IoT.DeviceManagement.Core.Repos;
using LagoVista.IoT.DeviceManagement.Repos;
using LagoVista.IoT.DeviceManagement.Rest.Controllers;
using LagoVista.IoT.Logging.Loggers;
using LagoVista.UserAdmin.Interfaces.Managers;
using LagoVista.UserAdmin.Interfaces.Repos.Orgs;
using LagoVista.UserAdmin.Models.Orgs;
using LagoVista.UserAdmin.Models.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using System;
using System.Security.Claims;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Provisioning.Tests
{
    [TestClass]
    public class DeviceUserProvisioningTests
    {
        private const string OrgId = "11111111111111111111111111111111";
        private const string ActorId = "22222222222222222222222222222222";
        private const string RepoId = "33333333333333333333333333333333";
        private const string InstanceId = "44444444444444444444444444444444";
        private const string ForeignId = "55555555555555555555555555555555";
        private const string OwnerId = "66666666666666666666666666666666";
        private const string ExistingId = "77777777777777777777777777777777";
        private static EntityHeader Org => EntityHeader.Create(OrgId, "Test Org");
        private static EntityHeader Actor => EntityHeader.Create(ActorId, "Caller");

        private sealed class Fixture
        {
            internal readonly Mock<IDeviceRepositoryManager> Repositories = new();
            internal readonly Mock<IDeviceManager> Devices = new();
            internal readonly Mock<IOrganizationManager> Organizations = new();
            internal readonly Mock<IOrgUserRepo> Members = new();
            internal readonly Mock<UserManager<AppUser>> Users = new(Mock.Of<IUserStore<AppUser>>(), null, null, null, null, null, null, null, null);
            internal readonly Organization Organization = new() { Id = OrgId, Name = "Test Org", Namespace = "testorg" };
            internal readonly DeviceRepository Repo = new() { Id = RepoId, Name = "Repository", OwnerOrganization = Org, Instance = EntityHeader.Create(InstanceId, "Instance") };
            internal readonly DeviceUserRegistrationRequest Request = new()
            {
                Email = "device@example.invalid", FirstName = "Device", LastName = "Account", Password = "Synthetic-Test-Password!",
                Device = new Device { DeviceId = "test-device", Name = "Test Device", DeviceRepository = EntityHeader.Create(RepoId, "Repository"), DeviceConfiguration = EntityHeader.Create(ForeignId, "Config") }
            };
            internal readonly AppUser Caller;
            internal readonly OrgUser Membership;
            internal readonly ClaimsPrincipal Principal;
            internal AppUser CreatedUser;
            internal string CreatedDeviceId;

            internal Fixture(bool client = false, bool admin = true)
            {
                Caller = new AppUser { Id = ActorId, EmailConfirmed = true, IsRuntimeuser = client,
                    LoginType = LoginTypes.AppUser, OwnerOrganization = Org, CurrentOrganization = Organization.CreateSummary() };
                Membership = new OrgUser(OrgId, ActorId) { IsOrgAdmin = admin };
                Principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimsFactory.CurrentUserId, ActorId),
                    new Claim(ClaimsFactory.CurrentOrgId, OrgId),
                    new Claim(ClaimsFactory.CurrentOrgName, "Test Org"),
                    new Claim(ClaimsFactory.InstanceId, InstanceId),
                    new Claim(ClaimsFactory.IsOrgAdmin, "False"),
                    new Claim(ClaimTypes.NameIdentifier, "caller"),
                    new Claim(ClaimTypes.GivenName, "Test"),
                    new Claim(ClaimTypes.Surname, "Caller")
                }, client ? "APIToken" : "Bearer"));
                Users.Setup(u => u.FindByIdAsync(ActorId)).ReturnsAsync(Caller);
                Members.Setup(m => m.GetOrgUserAsync(OrgId, ActorId)).ReturnsAsync(Membership);
                Repositories.Setup(r => r.GetDeviceRepositoryForDeviceUserAsync(RepoId, client ? InstanceId : null,
                    It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(Repo);
                Organizations.Setup(o => o.GetOrganizationAsync(OrgId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(Organization);
                Devices.Setup(d => d.GetDeviceByDeviceIdAsync(Repo, Request.Device.DeviceId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), false))
                    .ReturnsAsync((InvokeResult<Device>)null);
                Devices.Setup(d => d.AddDeviceAsync(Repo, It.IsAny<Device>(), false, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()))
                    .ReturnsAsync((DeviceRepository r, Device d, bool reassign, EntityHeader org, EntityHeader actor) =>
                    { CreatedDeviceId = d.Id.ToString(); return InvokeResult<Device>.Create(d); });
                Users.Setup(u => u.CreateAsync(It.IsAny<AppUser>(), Request.Password))
                    .Callback<AppUser, string>((user, password) => CreatedUser = user)
                    .ReturnsAsync(IdentityResult.Success);
                Organizations.Setup(o => o.AddUserToOrgAsync(OrgId, It.IsAny<string>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), true))
                    .ReturnsAsync(InvokeResult.Success);
                Devices.Setup(d => d.DeleteDeviceAsync(Repo, It.IsAny<string>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()))
                    .ReturnsAsync(InvokeResult.Success);
                Users.Setup(u => u.DeleteAsync(It.IsAny<AppUser>())).ReturnsAsync(IdentityResult.Success);
            }

            internal Task<InvokeResult<AppUser>> Run(bool client = false, bool replace = false) =>
                new DeviceUserProvisioning(Repositories.Object, Devices.Object, Organizations.Object, Users.Object, Members.Object)
                    .ProvisionAsync(Principal, Org, Actor, client ? null : RepoId, Request, replace, client);

            internal void AssertNoWrites()
            {
                Devices.Verify(d => d.AddDeviceAsync(It.IsAny<DeviceRepository>(), It.IsAny<Device>(), It.IsAny<bool>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
                Devices.Verify(d => d.ReplaceDeviceForUserAsync(It.IsAny<DeviceRepository>(), It.IsAny<Device>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
                Devices.Verify(d => d.DeleteDeviceAsync(It.IsAny<DeviceRepository>(), It.IsAny<string>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
                Users.Verify(u => u.CreateAsync(It.IsAny<AppUser>(), It.IsAny<string>()), Times.Never);
            }

            internal AppUser Existing()
            {
                var device = new Device { Id = ExistingId, DeviceId = Request.Device.DeviceId, Name = "Existing",
                    OwnerOrganization = Org, OwnerUser = EntityHeader.Create(OwnerId, "Owner"), DeviceRepository = EntityHeader.Create(RepoId, "Repository") };
                var owner = new AppUser { Id = OwnerId, IsUserDevice = true, EmailConfirmed = true, LoginType = LoginTypes.AppUser,
                    UserName = RepoId + "-" + Request.Email, CurrentOrganization = Organization.CreateSummary(),
                    PrimaryDevice = EntityHeader.Create(ExistingId, device.DeviceId), DeviceRepo = EntityHeader.Create(RepoId, "Repository") };
                Devices.Setup(d => d.GetDeviceByDeviceIdAsync(Repo, Request.Device.DeviceId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), false))
                    .ReturnsAsync(InvokeResult<Device>.Create(device));
                Users.Setup(u => u.FindByIdAsync(OwnerId)).ReturnsAsync(owner);
                Members.Setup(m => m.GetOrgUserAsync(OrgId, OwnerId)).ReturnsAsync(new OrgUser(OrgId, OwnerId));
                Devices.Setup(d => d.ReplaceDeviceForUserAsync(Repo, It.IsAny<Device>(), ExistingId, OwnerId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()))
                    .ReturnsAsync(InvokeResult<Device>.Create(device));
                return owner;
            }
        }

        [TestMethod]
        public async Task PortalOrdinaryMemberCannotReadRepositoryOrCreateDevice()
        {
            var f = new Fixture(admin: false);
            Assert.IsFalse((await f.Run()).Successful);
            f.Repositories.VerifyNoOtherCalls();
            f.AssertNoWrites();
        }

        [TestMethod]
        public async Task DisabledAndRevokedCallersCannotProvision()
        {
            var f = new Fixture();
            f.Caller.IsAccountDisabled = true;
            Assert.IsFalse((await f.Run()).Successful);
            f.Caller.IsAccountDisabled = false;
            f.Members.Setup(m => m.GetOrgUserAsync(OrgId, ActorId)).ReturnsAsync((OrgUser)null);
            Assert.IsFalse((await f.Run()).Successful);
            f.Repositories.VerifyNoOtherCalls();
            f.AssertNoWrites();
        }

        [TestMethod]
        public async Task RouteBodyMismatchRejectedBeforeRepositorySecrets()
        {
            var f = new Fixture();
            f.Request.Device.DeviceRepository = EntityHeader.Create(ForeignId, "Other");
            Assert.IsFalse((await f.Run()).Successful);
            f.Repositories.VerifyNoOtherCalls();
            f.AssertNoWrites();
        }

        [TestMethod]
        public async Task PortalAdminUsesAuthoritativeRepositoryAndServerGeneratedIdentity()
        {
            var f = new Fixture();
            var submittedId = f.Request.Device.Id.ToString();
            var result = await f.Run();
            Assert.IsTrue(result.Successful, result.ErrorMessage);
            Assert.AreNotEqual(submittedId, f.CreatedDeviceId);
            Assert.AreEqual(f.CreatedDeviceId, f.CreatedUser.PrimaryDevice.Id);
            Assert.AreEqual(RepoId, f.CreatedUser.DeviceRepo.Id);
            Assert.AreEqual((RepoId + "-" + f.Request.Email).ToUpperInvariant(), f.CreatedUser.UserName);
            Assert.IsFalse(f.CreatedUser.IsOrgAdmin);
            Assert.IsFalse(f.CreatedUser.IsSystemAdmin);
            Assert.IsTrue(f.CreatedUser.IsUserDevice);
            Assert.AreEqual(ActorId, f.CreatedUser.CreatedBy.Id);
        }

        [TestMethod]
        public async Task ClientApiRuntimeServiceAccountUsesBoundInstanceWithoutOrgAdmin()
        {
            var f = new Fixture(client: true, admin: false);
            var result = await f.Run(client: true);
            Assert.IsTrue(result.Successful, result.ErrorMessage);
            f.Repositories.Verify(r => r.GetDeviceRepositoryForDeviceUserAsync(RepoId, InstanceId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Once);
            Assert.AreEqual(RepoId, f.CreatedUser.DeviceRepo.Id);
        }

        [TestMethod]
        public async Task ClientApiDeniesHumanOrWrongAuthenticationScheme()
        {
            var f = new Fixture(client: true, admin: true);
            f.Caller.IsRuntimeuser = false;
            Assert.IsFalse((await f.Run(client: true)).Successful);
            var portal = new Fixture();
            Assert.IsFalse((await portal.Run(client: true)).Successful);
            f.Repositories.VerifyNoOtherCalls();
            portal.Repositories.VerifyNoOtherCalls();
            f.AssertNoWrites();
            portal.AssertNoWrites();
        }

        [TestMethod]
        public async Task ClientApiDeniesRepositoryOutsideBoundInstance()
        {
            var f = new Fixture(client: true, admin: false);
            f.Repo.Instance = EntityHeader.Create(ForeignId, "Wrong instance");
            Assert.IsFalse((await f.Run(client: true)).Successful);
            f.AssertNoWrites();
        }

        [TestMethod]
        public async Task FailedNewAccountDeletesOnlyFreshDeviceIdEvenWhenReplaceRequested()
        {
            var f = new Fixture();
            f.Users.Setup(u => u.CreateAsync(It.IsAny<AppUser>(), f.Request.Password))
                .ReturnsAsync(IdentityResult.Failed(new IdentityError { Description = "Synthetic rejection" }));
            Assert.IsFalse((await f.Run(replace: true)).Successful);
            Assert.IsNotNull(f.CreatedDeviceId);
            f.Devices.Verify(d => d.DeleteDeviceAsync(f.Repo, f.CreatedDeviceId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Once);
            f.Devices.Verify(d => d.GetDeviceByDeviceIdAsync(f.Repo, f.Request.Device.DeviceId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), false), Times.Once);
            f.Devices.Verify(d => d.AddDeviceAsync(f.Repo, It.IsAny<Device>(), true, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
        }

        [TestMethod]
        public async Task FailedMembershipCompensatesOnlyNewAccountAndNewDevice()
        {
            var f = new Fixture();
            f.Organizations.Setup(o => o.AddUserToOrgAsync(OrgId, It.IsAny<string>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), true))
                .ReturnsAsync(InvokeResult.FromError("Synthetic enrollment rejection"));
            Assert.IsFalse((await f.Run()).Successful);
            f.Users.Verify(u => u.DeleteAsync(f.CreatedUser), Times.Once);
            f.Devices.Verify(d => d.DeleteDeviceAsync(f.Repo, f.CreatedDeviceId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Once);
        }

        [TestMethod]
        public async Task ReplacementRetainsExistingUserAndDoesNotCreateOrDeleteAccount()
        {
            var f = new Fixture();
            var owner = f.Existing();
            owner.PasswordHash = "synthetic-hash";
            owner.SecurityStamp = "synthetic-stamp";
            owner.AuthenticatorKey = "synthetic-mfa";
            owner.RecoveryCodes = "synthetic-recovery";
            var result = await f.Run(replace: true);
            Assert.IsTrue(result.Successful, result.ErrorMessage);
            Assert.AreEqual(owner.Id, result.Result.Id);
            Assert.AreNotSame(owner, result.Result);
            Assert.IsNull(result.Result.PasswordHash);
            Assert.IsNull(result.Result.SecurityStamp);
            Assert.IsNull(result.Result.AuthenticatorKey);
            Assert.IsNull(result.Result.RecoveryCodes);
            Assert.AreEqual("synthetic-hash", owner.PasswordHash);
            f.Devices.Verify(d => d.ReplaceDeviceForUserAsync(f.Repo, It.Is<Device>(v => v.Id.ToString() == ExistingId && v.OwnerUser.Id == OwnerId),
                ExistingId, OwnerId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Once);
            f.Users.Verify(u => u.CreateAsync(It.IsAny<AppUser>(), It.IsAny<string>()), Times.Never);
            f.Users.Verify(u => u.DeleteAsync(It.IsAny<AppUser>()), Times.Never);
            f.Devices.Verify(d => d.DeleteDeviceAsync(It.IsAny<DeviceRepository>(), It.IsAny<string>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
        }

        [TestMethod]
        public async Task FailedReplacementNeverDeletesExistingDevice()
        {
            var f = new Fixture();
            f.Existing();
            f.Devices.Setup(d => d.ReplaceDeviceForUserAsync(f.Repo, It.IsAny<Device>(), ExistingId, OwnerId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()))
                .ReturnsAsync(InvokeResult<Device>.FromError("Synthetic replacement rejection"));
            Assert.IsFalse((await f.Run(replace: true)).Successful);
            f.Users.Verify(u => u.CreateAsync(It.IsAny<AppUser>(), It.IsAny<string>()), Times.Never);
            f.Devices.Verify(d => d.DeleteDeviceAsync(It.IsAny<DeviceRepository>(), It.IsAny<string>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
        }

        [TestMethod]
        public async Task ReplacementRejectsDifferentAccountIdentity()
        {
            var f = new Fixture();
            var owner = f.Existing();
            owner.UserName = "different-user";
            Assert.IsFalse((await f.Run(replace: true)).Successful);
            f.AssertNoWrites();
        }

        [TestMethod]
        public async Task RealRepositoryManagerRejectsForeignPublicRepositoryBeforeSecrets()
        {
            var records = new Mock<IDeviceRepositoryRepo>();
            var storage = new Mock<ISecureStorage>(MockBehavior.Strict);
            var repo = new DeviceRepository { Id = RepoId, Name = "Foreign public repository", IsPublic = true,
                OwnerOrganization = EntityHeader.Create(ForeignId, "Foreign"), Instance = EntityHeader.Create(InstanceId, "Instance") };
            records.Setup(r => r.GetDeviceRepositoryAsync(RepoId)).ReturnsAsync(repo);
            records.Setup(r => r.GetDeviceRepositoryForInstanceAsync(InstanceId)).ReturnsAsync(repo);
            var manager = new DeviceRepositoryManager(Mock.Of<IDeviceManagementSettings>(), records.Object, Mock.Of<IAdminLogger>(),
                Mock.Of<ICacheProvider>(), storage.Object, Mock.Of<IAppConfig>(), Mock.Of<IOrganizationRepo>(), Mock.Of<IDependencyManager>(), Mock.Of<ISecurity>());
            await Assert.ThrowsExceptionAsync<UnauthorizedAccessException>(() => manager.GetDeviceRepositoryForDeviceUserAsync(RepoId, null, Org, Actor));
            await Assert.ThrowsExceptionAsync<UnauthorizedAccessException>(() => manager.GetDeviceRepositoryForDeviceUserAsync(RepoId, InstanceId, Org, Actor));
            storage.VerifyNoOtherCalls();
            records.Verify(r => r.UpdateDeviceRepositoryAsync(It.IsAny<DeviceRepository>()), Times.Never);
        }

        [TestMethod]
        public async Task RealRepositoryManagerRejectsBodyRepositoryMismatchBeforeSecrets()
        {
            var records = new Mock<IDeviceRepositoryRepo>();
            var storage = new Mock<ISecureStorage>(MockBehavior.Strict);
            var repo = new DeviceRepository { Id = RepoId, OwnerOrganization = Org, Instance = EntityHeader.Create(InstanceId, "Instance") };
            records.Setup(r => r.GetDeviceRepositoryForInstanceAsync(InstanceId)).ReturnsAsync(repo);
            var manager = new DeviceRepositoryManager(Mock.Of<IDeviceManagementSettings>(), records.Object, Mock.Of<IAdminLogger>(),
                Mock.Of<ICacheProvider>(), storage.Object, Mock.Of<IAppConfig>(), Mock.Of<IOrganizationRepo>(), Mock.Of<IDependencyManager>(), Mock.Of<ISecurity>());
            await Assert.ThrowsExceptionAsync<UnauthorizedAccessException>(() => manager.GetDeviceRepositoryForDeviceUserAsync(ForeignId, InstanceId, Org, Actor));
            storage.VerifyNoOtherCalls();
            records.Verify(r => r.UpdateDeviceRepositoryAsync(It.IsAny<DeviceRepository>()), Times.Never);
        }
    }
}
