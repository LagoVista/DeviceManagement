using LagoVista.AspNetCore.Identity.Managers;
using LagoVista.Core.Exceptions;
using LagoVista.Core.Models;
using LagoVista.Core.Validation;
using LagoVista.IoT.DeviceManagement.Core;
using LagoVista.IoT.DeviceManagement.Core.Managers;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.IoT.DeviceManagement.Rest.Controllers;
using LagoVista.IoT.Logging.Loggers;
using LagoVista.UserAdmin.Interfaces.Repos.Orgs;
using LagoVista.UserAdmin.Models.Orgs;
using LagoVista.UserAdmin.Models.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using System;
using System.Security.Claims;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Provisioning.Tests
{
    [TestClass]
    public class DeviceOwnerAdministrationTests
    {
        private const string OrgId = "11111111111111111111111111111111";
        private const string ActorId = "22222222222222222222222222222222";
        private const string RepoId = "33333333333333333333333333333333";
        private const string OwnerId = "44444444444444444444444444444444";
        private const string DeviceId = "55555555555555555555555555555555";
        private const string ForeignId = "66666666666666666666666666666666";

        private sealed class Fixture
        {
            internal readonly Mock<IDeviceOwnerManager> Owners = new();
            internal readonly Mock<IDeviceRepositoryManager> Repos = new();
            internal readonly Mock<IOrgUserRepo> Memberships = new();
            internal readonly Mock<UserManager<AppUser>> Users = new(Mock.Of<IUserStore<AppUser>>(), null, null, null, null, null, null, null, null);
            internal readonly AppUser User = new AppUser { Id = ActorId, EmailConfirmed = true, LoginType = LoginTypes.AppUser,
                CurrentOrganization = new Organization { Id = OrgId, Name = "Organization", Namespace = "testorg" }.CreateSummary() };
            internal readonly OrgUser Membership = new OrgUser(OrgId, ActorId) { IsOrgAdmin = true };
            internal readonly DeviceRepository Repo = new DeviceRepository { Id = RepoId, Name = "Repository", OwnerOrganization = EntityHeader.Create(OrgId, "Organization") };
            internal readonly DeviceOwnerManagementController Controller;
            internal readonly ClaimsIdentity Identity;

            internal Fixture(string scheme = "Bearer")
            {
                Identity = new ClaimsIdentity(new[]
                {
                    new Claim(ClaimsFactory.CurrentUserId, ActorId),
                    new Claim(ClaimsFactory.CurrentOrgId, OrgId),
                    new Claim(ClaimsFactory.CurrentOrgName, "Organization"),
                    new Claim(ClaimsFactory.CurrentOrgNamespace, "testorg"),
                    new Claim(ClaimsFactory.IsOrgAdmin, "False"),
                    new Claim(ClaimTypes.NameIdentifier, "caller"),
                    new Claim(ClaimTypes.GivenName, "Test"),
                    new Claim(ClaimTypes.Surname, "Caller")
                }, scheme);
                Users.Setup(x => x.FindByIdAsync(ActorId)).ReturnsAsync(User);
                Memberships.Setup(x => x.GetOrgUserAsync(OrgId, ActorId)).ReturnsAsync(Membership);
                Controller = new DeviceOwnerManagementController(Owners.Object, Repos.Object, Users.Object, Mock.Of<IAdminLogger>(), Memberships.Object)
                {
                    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(Identity) } }
                };
            }

            internal async Task AssertAllDenied()
            {
                var owner = new DeviceOwnerUser { Id = OwnerId };
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.GetOwnersAsync());
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.GetOwnerAsync(OwnerId));
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.GetOwnerDevicesAsync(OwnerId));
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.CreateOwnerAsync(owner));
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.UpdateOwnerAsync(owner));
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.DeleteOwnerAsync(OwnerId));
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.AssignOwnerAsync(RepoId, DeviceId, OwnerId, true));
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.RemoveOwnerAsync(RepoId, DeviceId, OwnerId));
                await Assert.ThrowsExceptionAsync<NotAuthorizedException>(() => Controller.CreateOwnerFactory());
                Owners.VerifyNoOtherCalls();
                Repos.VerifyNoOtherCalls();
            }
        }

        [TestMethod]
        public async Task OrdinaryMemberWithStaleAdminClaimDeniedAllNineActionsBeforeRepositoryOrOwnerReads()
        {
            var f = new Fixture();
            f.Membership.IsOrgAdmin = false;
            f.Identity.AddClaim(new Claim(ClaimsFactory.IsOrgAdmin, "True"));
            await f.AssertAllDenied();
        }

        [TestMethod]
        public async Task DisabledAndRevokedAdministratorsDenied()
        {
            var disabled = new Fixture();
            disabled.User.IsAccountDisabled = true;
            await disabled.AssertAllDenied();
            var revoked = new Fixture();
            revoked.Memberships.Setup(x => x.GetOrgUserAsync(OrgId, ActorId)).ReturnsAsync((OrgUser)null);
            await revoked.AssertAllDenied();
        }

        [TestMethod]
        public async Task RuntimeAndDeviceIdentitiesCannotUseAdministrativeEndpoints()
        {
            var runtime = new Fixture("APIToken");
            runtime.User.IsRuntimeuser = true;
            await runtime.AssertAllDenied();
            var owner = new Fixture();
            owner.Identity.AddClaim(new Claim(ClaimsFactory.Logintype, nameof(DeviceOwnerUser)));
            await owner.AssertAllDenied();
            var provisional = new Fixture();
            provisional.Identity.AddClaim(new Claim(ClaimsFactory.IdentityStage, ClaimsFactory.ProvisionalIdentityStage));
            await provisional.AssertAllDenied();
        }

        [TestMethod]
        public async Task LiveAdministratorCanReadAndUsesCredentialSafeResponse()
        {
            var f = new Fixture();
            var stored = new DeviceOwnerUser { Id = OwnerId, PasswordHash = "synthetic-hash", Password = "synthetic-password", PasswordConfirm = "synthetic-confirm" };
            f.Owners.Setup(x => x.GetOwnerByIdAsync(OwnerId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(InvokeResult<DeviceOwnerUser>.Create(stored));
            var result = await f.Controller.GetOwnerAsync(OwnerId);
            Assert.IsTrue(result.Successful);
            Assert.AreEqual(stored.Id, result.Result.Id);
            Assert.IsNull(result.Result.PasswordHash);
            Assert.IsNull(result.Result.Password);
            Assert.IsNull(result.Result.PasswordConfirm);
            Assert.AreEqual("synthetic-hash", stored.PasswordHash);
        }

        [TestMethod]
        public async Task AdministratorAssignmentAndRemovalUseStrictRepositoryResolution()
        {
            var f = new Fixture();
            f.Repos.Setup(r => r.GetDeviceRepositoryForDeviceUserAsync(RepoId, null, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(f.Repo);
            f.Owners.Setup(x => x.AssignOwnerToDeviceAsync(f.Repo, DeviceId, OwnerId, true, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(InvokeResult.Success);
            f.Owners.Setup(x => x.RemoveOwnerFromDeviceAsync(f.Repo, DeviceId, OwnerId, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>())).ReturnsAsync(InvokeResult.Success);
            Assert.IsTrue((await f.Controller.AssignOwnerAsync(RepoId, DeviceId, OwnerId, true)).Successful);
            Assert.IsTrue((await f.Controller.RemoveOwnerAsync(RepoId, DeviceId, OwnerId)).Successful);
            f.Repos.Verify(r => r.GetDeviceRepositoryForDeviceUserAsync(RepoId, null, It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Exactly(2));
            f.Repos.Verify(r => r.GetDeviceRepositoryWithSecretsAsync(It.IsAny<string>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>(), It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
        }

        [TestMethod]
        public async Task AdministrativeCreateUsesServerIdentityAndDoesNotImportAssociationOrCredentialFields()
        {
            var f = new Fixture();
            var submitted = new DeviceOwnerUser { Id = OwnerId, Name = "New owner", Key = "newowner", PasswordHash = "synthetic-untrusted", Password = "synthetic-password",
                CurrentRepo = EntityHeader.Create(ForeignId, "Foreign") };
            submitted.Devices.Add(new DeviceOwnerDevices { Device = EntityHeader.Create(DeviceId, "Device"), DeviceRepository = EntityHeader.Create(ForeignId, "Foreign") });
            DeviceOwnerUser created = null;
            f.Owners.Setup(x => x.CreateOwnerAsync(It.IsAny<DeviceOwnerUser>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()))
                .Callback<DeviceOwnerUser, EntityHeader, EntityHeader>((owner, org, actor) => created = owner).ReturnsAsync(InvokeResult.Success);
            Assert.IsTrue((await f.Controller.CreateOwnerAsync(submitted)).Successful);
            Assert.IsNotNull(created);
            Assert.AreNotEqual(submitted.Id, created.Id);
            Assert.AreEqual(OrgId, created.OwnerOrganization.Id);
            Assert.AreEqual(ActorId, created.CreatedBy.Id);
            Assert.AreEqual(0, created.Devices.Count);
            Assert.IsNull(created.CurrentRepo);
            Assert.IsNull(created.PasswordHash);
            Assert.IsNull(created.Password);
        }

        [TestMethod]
        public async Task ForeignOrganizationInAdministrativeCreateRejectedBeforeManager()
        {
            var f = new Fixture();
            var submitted = new DeviceOwnerUser { OwnerOrganization = EntityHeader.Create(ForeignId, "Foreign") };
            Assert.IsFalse((await f.Controller.CreateOwnerAsync(submitted)).Successful);
            f.Owners.VerifyNoOtherCalls();
        }
    }
}
