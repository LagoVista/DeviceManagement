using LagoVista.Core.Models;
using LagoVista.Core.Validation;
using LagoVista.IoT.DeviceAdmin.Interfaces.Repos;
using LagoVista.IoT.DeviceAdmin.Models;
using LagoVista.IoT.DeviceManagement.Core.Managers;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.UserAdmin.Interfaces.Repos.Account;
using LagoVista.UserAdmin.Models.Users;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Core.Tests.DeviceDataTests
{
    [TestClass]
    public class DeviceOwnerManagerTests
    {
        private const string OrgId = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        private const string OtherOrgId = "EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE";
        private const string UserId = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
        private const string RepoId = "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
        private const string OwnerId = "DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD";
        private const string OtherOwnerId = "11111111111111111111111111111111";
        private const string AssociationId = "22222222222222222222222222222222";
        private const string DeviceId = "33333333333333333333333333333333";
        private const string DeviceTypeId = "44444444444444444444444444444444";
        private const string ProductId = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF";

        private Mock<IDeviceOwnerRepo> _ownerRepo;
        private Mock<IDeviceRepositoryManager> _repoManager;
        private Mock<IDeviceManager> _deviceManager;
        private Mock<IDeviceTypeRepo> _deviceTypeRepo;
        private DeviceOwnerManager _manager;
        private EntityHeader _org;
        private EntityHeader _user;
        private DeviceRepository _repo;

        [TestInitialize]
        public void Init()
        {
            _ownerRepo = new Mock<IDeviceOwnerRepo>();
            _repoManager = new Mock<IDeviceRepositoryManager>();
            _deviceManager = new Mock<IDeviceManager>();
            _deviceTypeRepo = new Mock<IDeviceTypeRepo>();
            _manager = new DeviceOwnerManager(_ownerRepo.Object, _repoManager.Object, _deviceManager.Object, _deviceTypeRepo.Object);
            _org = EntityHeader.Create(OrgId, "Org One");
            _user = EntityHeader.Create(UserId, "Admin");
            _repo = new DeviceRepository { Id = RepoId, Name = "Repo One", OwnerOrganization = _org };
        }

        [TestMethod]
        public async Task CreateOwnerRejectsDifferentOrganization()
        {
            var owner = CreateOwner(OwnerId, OtherOrgId);

            var result = await _manager.CreateOwnerAsync(owner, _org, _user);

            Assert.IsFalse(result.Successful);
            _ownerRepo.Verify(x => x.AddUserAsync(It.IsAny<DeviceOwnerUser>()), Times.Never);
        }

        [TestMethod]
        public async Task GetOwnerRejectsDifferentOrganization()
        {
            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(CreateOwner(OwnerId, OtherOrgId));

            var result = await _manager.GetOwnerByIdAsync(OwnerId, _org, _user);

            Assert.IsFalse(result.Successful);
        }

        [TestMethod]
        public async Task AssignOwnerAddsAssociationAndSetsDeviceOwner()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            var device = CreateDevice();
            var deviceType = new DeviceType { Product = EntityHeader.Create(ProductId, "Product One") };

            _ownerRepo.Setup(x => x.FindByIdAsync(owner.Id)).ReturnsAsync(owner);
            _deviceManager.Setup(x => x.GetDeviceByIdAsync(_repo, device.Id, _org, _user, false))
                .ReturnsAsync(InvokeResult<Device>.Create(device));
            _deviceTypeRepo.Setup(x => x.GetDeviceTypeAsync(device.DeviceType.Id)).ReturnsAsync(deviceType);
            _ownerRepo.Setup(x => x.AddOwnedDeviceAsync(_org.Id, owner.Id, It.IsAny<DeviceOwnerDevices>()))
                .ReturnsAsync(owner);
            _deviceManager.Setup(x => x.UpdateDeviceAsync(_repo, device, _org, _user))
                .ReturnsAsync(InvokeResult<Device>.Create(device));

            var result = await _manager.AssignOwnerToDeviceAsync(_repo, device.Id, owner.Id, false, _org, _user);

            Assert.IsTrue(result.Successful);
            Assert.AreEqual(owner.Id.ToString(), device.DeviceOwner.Id.ToString());
            _ownerRepo.Verify(x => x.AddOwnedDeviceAsync(_org.Id, owner.Id,
                It.Is<DeviceOwnerDevices>(d => d.Device.Id == device.Id && d.DeviceId == device.DeviceId)), Times.Once);
            _deviceManager.Verify(x => x.UpdateDeviceAsync(_repo, device, _org, _user), Times.Once);
        }

        [TestMethod]
        public async Task AssignOwnerDoesNotReplaceExistingOwnerWithoutConfirmation()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            var device = CreateDevice();
            device.DeviceOwner = EntityHeader.Create(OtherOwnerId, "Other Owner");

            _ownerRepo.Setup(x => x.FindByIdAsync(owner.Id)).ReturnsAsync(owner);
            _deviceManager.Setup(x => x.GetDeviceByIdAsync(_repo, device.Id, _org, _user, false))
                .ReturnsAsync(InvokeResult<Device>.Create(device));

            var result = await _manager.AssignOwnerToDeviceAsync(_repo, device.Id, owner.Id, false, _org, _user);

            Assert.IsFalse(result.Successful);
            _ownerRepo.Verify(x => x.AddOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DeviceOwnerDevices>()), Times.Never);
            _deviceManager.Verify(x => x.UpdateDeviceAsync(It.IsAny<DeviceRepository>(), It.IsAny<Device>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
        }

        [TestMethod]
        public async Task RemoveOwnerRemovesAssociationAndClearsDeviceOwner()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            var device = CreateDevice();
            device.DeviceOwner = owner.ToEntityHeader();
            var association = new DeviceOwnerDevices
            {
                Id = AssociationId,
                Device = device.ToEntityHeader(),
                DeviceId = device.DeviceId,
                DeviceRepository = _repo.ToEntityHeader()
            };
            owner.Devices.Add(association);

            _ownerRepo.Setup(x => x.FindByIdAsync(owner.Id)).ReturnsAsync(owner);
            _deviceManager.Setup(x => x.GetDeviceByIdAsync(_repo, device.Id, _org, _user, false))
                .ReturnsAsync(InvokeResult<Device>.Create(device));
            _ownerRepo.Setup(x => x.RemoveOwnedDeviceAsync(_org.Id, owner.Id, association.Id)).ReturnsAsync(owner);
            _deviceManager.Setup(x => x.UpdateDeviceAsync(_repo, device, _org, _user))
                .ReturnsAsync(InvokeResult<Device>.Create(device));

            var result = await _manager.RemoveOwnerFromDeviceAsync(_repo, device.Id, owner.Id, _org, _user);

            Assert.IsTrue(result.Successful);
            Assert.IsTrue(EntityHeader.IsNullOrEmpty(device.DeviceOwner));
            _ownerRepo.Verify(x => x.RemoveOwnedDeviceAsync(_org.Id, owner.Id, association.Id), Times.Once);
            _deviceManager.Verify(x => x.UpdateDeviceAsync(_repo, device, _org, _user), Times.Once);
        }

        [TestMethod]
        public async Task CreateOwnerUsesCurrentOrganizationAndPersists()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            _ownerRepo.Setup(x => x.AddUserAsync(owner)).ReturnsAsync(InvokeResult.Success);

            var result = await _manager.CreateOwnerAsync(owner, _org, _user);

            Assert.IsTrue(result.Successful);
            Assert.AreEqual(OrgId, owner.OwnerOrganization.Id.ToString());
            _ownerRepo.Verify(x => x.AddUserAsync(owner), Times.Once);
        }

        [TestMethod]
        public async Task UpdateOwnerPreservesStoredOrganization()
        {
            var existing = CreateOwner(OwnerId, OrgId);
            var update = CreateOwner(OwnerId, OtherOrgId);
            update.FirstName = "Updated";

            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(existing);
            existing.PasswordHash = "synthetic-existing-hash";
            existing.PhoneNumber = "5550100";
            existing.Devices.Add(new DeviceOwnerDevices { Id = AssociationId, Device = EntityHeader.Create(DeviceId, "Existing"), DeviceRepository = _repo.ToEntityHeader() });
            update.PasswordHash = "synthetic-untrusted-hash";
            update.PhoneNumber = "5550199";
            update.Devices.Add(new DeviceOwnerDevices { Device = EntityHeader.Create(OtherOwnerId, "Untrusted") });
            _ownerRepo.Setup(x => x.UpdateUserAsync(existing)).ReturnsAsync(InvokeResult.Success);

            var result = await _manager.UpdateOwnerAsync(update, _org, _user);

            Assert.IsTrue(result.Successful);
            Assert.AreEqual(OrgId, existing.OwnerOrganization.Id.ToString());
            Assert.AreEqual("Updated", existing.FirstName);
            Assert.AreEqual("synthetic-existing-hash", existing.PasswordHash);
            Assert.AreEqual("5550100", existing.PhoneNumber);
            Assert.AreEqual(AssociationId, existing.Devices[0].Id);
            _ownerRepo.Verify(x => x.UpdateUserAsync(existing), Times.Once);
            _ownerRepo.Verify(x => x.UpdateUserAsync(update), Times.Never);
        }

        [TestMethod]
        public async Task DeleteOwnerWithoutDevicesDeletesOwnerRecord()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(owner);
            _ownerRepo.Setup(x => x.DeleteUserAsync(_org.Id, owner.Id)).ReturnsAsync(InvokeResult.Success);

            var result = await _manager.DeleteOwnerAsync(owner.Id, _org, _user);

            Assert.IsTrue(result.Successful);
            _ownerRepo.Verify(x => x.DeleteUserAsync(_org.Id, owner.Id), Times.Once);
        }

        [TestMethod]
        public async Task ForeignRepositoryDeniedBeforeDeviceLookup()
        {
            _repo.OwnerOrganization = EntityHeader.Create(OtherOrgId, "Foreign");
            var owner = CreateOwner(OwnerId, OrgId);
            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(owner);
            Assert.IsFalse((await _manager.AssignOwnerToDeviceAsync(_repo, DeviceId, OwnerId, true, _org, _user)).Successful);
            Assert.IsFalse((await _manager.RemoveOwnerFromDeviceAsync(_repo, DeviceId, OwnerId, _org, _user)).Successful);
            _deviceManager.VerifyNoOtherCalls();
            _ownerRepo.Verify(x => x.AddOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DeviceOwnerDevices>()), Times.Never);
            _ownerRepo.Verify(x => x.RemoveOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [TestMethod]
        public async Task ForeignPersistedDeviceOrMismatchedRepositoryCannotBeAssignedOrRemoved()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            var device = CreateDevice();
            device.OwnerOrganization = EntityHeader.Create(OtherOrgId, "Foreign");
            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(owner);
            _deviceManager.Setup(x => x.GetDeviceByIdAsync(_repo, DeviceId, _org, _user, false)).ReturnsAsync(InvokeResult<Device>.Create(device));
            Assert.IsFalse((await _manager.AssignOwnerToDeviceAsync(_repo, DeviceId, OwnerId, true, _org, _user)).Successful);
            device.OwnerOrganization = _org;
            device.DeviceRepository = EntityHeader.Create(OtherOrgId, "Different repository");
            Assert.IsFalse((await _manager.RemoveOwnerFromDeviceAsync(_repo, DeviceId, OwnerId, _org, _user)).Successful);
            _ownerRepo.Verify(x => x.AddOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DeviceOwnerDevices>()), Times.Never);
            _ownerRepo.Verify(x => x.RemoveOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _deviceManager.Verify(x => x.UpdateDeviceAsync(It.IsAny<DeviceRepository>(), It.IsAny<Device>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
        }

        [TestMethod]
        public async Task ReplacementRejectsForeignPreviousOwnerWithoutMutation()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            var device = CreateDevice();
            device.DeviceOwner = EntityHeader.Create(OtherOwnerId, "Previous");
            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(owner);
            _ownerRepo.Setup(x => x.FindByIdAsync(OtherOwnerId)).ReturnsAsync(CreateOwner(OtherOwnerId, OtherOrgId));
            _deviceManager.Setup(x => x.GetDeviceByIdAsync(_repo, DeviceId, _org, _user, false)).ReturnsAsync(InvokeResult<Device>.Create(device));
            Assert.IsFalse((await _manager.AssignOwnerToDeviceAsync(_repo, DeviceId, OwnerId, true, _org, _user)).Successful);
            _ownerRepo.Verify(x => x.AddOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DeviceOwnerDevices>()), Times.Never);
            _ownerRepo.Verify(x => x.RemoveOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _deviceManager.Verify(x => x.UpdateDeviceAsync(It.IsAny<DeviceRepository>(), It.IsAny<Device>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
        }

        [TestMethod]
        public async Task ReplacementFailureRetainsPreviousAssociation()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            var previous = CreateOwner(OtherOwnerId, OrgId);
            var device = CreateDevice();
            device.DeviceOwner = previous.ToEntityHeader();
            previous.Devices.Add(new DeviceOwnerDevices { Id = AssociationId, Device = device.ToEntityHeader(), DeviceRepository = _repo.ToEntityHeader() });
            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(owner);
            _ownerRepo.Setup(x => x.FindByIdAsync(OtherOwnerId)).ReturnsAsync(previous);
            _deviceManager.Setup(x => x.GetDeviceByIdAsync(_repo, DeviceId, _org, _user, false)).ReturnsAsync(InvokeResult<Device>.Create(device));
            _deviceTypeRepo.Setup(x => x.GetDeviceTypeAsync(device.DeviceType.Id)).ReturnsAsync(new DeviceType { Product = EntityHeader.Create(ProductId, "Product") });
            _ownerRepo.Setup(x => x.AddOwnedDeviceAsync(OrgId, OwnerId, It.IsAny<DeviceOwnerDevices>())).ReturnsAsync(owner);
            _deviceManager.Setup(x => x.UpdateDeviceAsync(_repo, device, _org, _user)).ReturnsAsync(InvokeResult<Device>.FromError("Synthetic failure"));
            Assert.IsFalse((await _manager.AssignOwnerToDeviceAsync(_repo, DeviceId, OwnerId, true, _org, _user)).Successful);
            _ownerRepo.Verify(x => x.RemoveOwnedDeviceAsync(OrgId, OtherOwnerId, AssociationId), Times.Never);
        }

        [TestMethod]
        public async Task RemoveFailureRetainsAssociation()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            var device = CreateDevice();
            device.DeviceOwner = owner.ToEntityHeader();
            owner.Devices.Add(new DeviceOwnerDevices { Id = AssociationId, Device = device.ToEntityHeader(), DeviceRepository = _repo.ToEntityHeader() });
            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(owner);
            _deviceManager.Setup(x => x.GetDeviceByIdAsync(_repo, DeviceId, _org, _user, false)).ReturnsAsync(InvokeResult<Device>.Create(device));
            _deviceManager.Setup(x => x.UpdateDeviceAsync(_repo, device, _org, _user)).ReturnsAsync(InvokeResult<Device>.FromError("Synthetic failure"));
            Assert.IsFalse((await _manager.RemoveOwnerFromDeviceAsync(_repo, DeviceId, OwnerId, _org, _user)).Successful);
            _ownerRepo.Verify(x => x.RemoveOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [TestMethod]
        public async Task RemoveDoesNotTouchAssociationForSameIdInDifferentRepository()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            var device = CreateDevice();
            device.DeviceOwner = EntityHeader.Create(OtherOwnerId, "Current owner");
            owner.Devices.Add(new DeviceOwnerDevices { Id = AssociationId, Device = device.ToEntityHeader(), DeviceRepository = EntityHeader.Create(OtherOrgId, "Different repository") });
            _ownerRepo.Setup(x => x.FindByIdAsync(OwnerId)).ReturnsAsync(owner);
            _deviceManager.Setup(x => x.GetDeviceByIdAsync(_repo, DeviceId, _org, _user, false)).ReturnsAsync(InvokeResult<Device>.Create(device));
            Assert.IsTrue((await _manager.RemoveOwnerFromDeviceAsync(_repo, DeviceId, OwnerId, _org, _user)).Successful);
            _ownerRepo.Verify(x => x.RemoveOwnedDeviceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            _deviceManager.Verify(x => x.UpdateDeviceAsync(It.IsAny<DeviceRepository>(), It.IsAny<Device>(), It.IsAny<EntityHeader>(), It.IsAny<EntityHeader>()), Times.Never);
        }

        [TestMethod]
        public async Task CreateRejectsSubmittedAssociations()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            owner.Devices.Add(new DeviceOwnerDevices { Device = EntityHeader.Create(DeviceId, "Untrusted"), DeviceRepository = _repo.ToEntityHeader() });
            Assert.IsFalse((await _manager.CreateOwnerAsync(owner, _org, _user)).Successful);
            _ownerRepo.Verify(x => x.AddUserAsync(It.IsAny<DeviceOwnerUser>()), Times.Never);
        }

        [TestMethod]
        public void OwnerResponseDoesNotReturnCredentialMaterialOrMutateStoredOwner()
        {
            var owner = CreateOwner(OwnerId, OrgId);
            owner.PasswordHash = "synthetic-hash";
            owner.Password = "synthetic-password";
            owner.PasswordConfirm = "synthetic-confirm";
            var response = DeviceOwnerManager.SafeOwnerResponse(owner);
            Assert.AreEqual(owner.Id, response.Id);
            Assert.IsNull(response.PasswordHash);
            Assert.IsNull(response.Password);
            Assert.IsNull(response.PasswordConfirm);
            Assert.AreEqual("synthetic-hash", owner.PasswordHash);
        }

        private static DeviceOwnerUser CreateOwner(string id, string orgId) => new DeviceOwnerUser
        {
            Id = id,
            Key = id,
            UserName = id,
            FirstName = "Test",
            LastName = "Owner",
            OwnerOrganization = EntityHeader.Create(orgId, orgId)
        };

        private Device CreateDevice() => new Device
        {
            Id = DeviceId,
            Key = "device1",
            Name = "Device One",
            DeviceId = "serial-1",
            DeviceRepository = _repo.ToEntityHeader(),
            OwnerOrganization = _org,
            DeviceType = EntityHeader<DeviceType>.Create(new DeviceType { Id = DeviceTypeId, Name = "Type One" })
        };
    }
}
