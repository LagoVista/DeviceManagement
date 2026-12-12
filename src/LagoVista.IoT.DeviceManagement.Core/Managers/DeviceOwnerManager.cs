using LagoVista.Core;
using LagoVista.Core.Models;
using LagoVista.Core.Models.UIMetaData;
using LagoVista.Core.Validation;
using LagoVista.IoT.DeviceAdmin.Interfaces.Repos;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.UserAdmin.Interfaces.Repos.Account;
using LagoVista.UserAdmin.Models.Users;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Core.Managers
{
    public class DeviceOwnerManager : IDeviceOwnerManager
    {
        private readonly IDeviceOwnerRepo _deviceOwnerRepo;
        private readonly IDeviceRepositoryManager _deviceRepositoryManager;
        private readonly IDeviceManager _deviceManager;
        private readonly IDeviceTypeRepo _deviceTypeRepo;

        public DeviceOwnerManager(IDeviceOwnerRepo deviceOwnerRepo,
                                  IDeviceRepositoryManager deviceRepositoryManager,
                                  IDeviceManager deviceManager,
                                  IDeviceTypeRepo deviceTypeRepo)
        {
            _deviceOwnerRepo = deviceOwnerRepo ?? throw new ArgumentNullException(nameof(deviceOwnerRepo));
            _deviceRepositoryManager = deviceRepositoryManager ?? throw new ArgumentNullException(nameof(deviceRepositoryManager));
            _deviceManager = deviceManager ?? throw new ArgumentNullException(nameof(deviceManager));
            _deviceTypeRepo = deviceTypeRepo ?? throw new ArgumentNullException(nameof(deviceTypeRepo));
        }

        public async Task<InvokeResult> CreateOwnerAsync(DeviceOwnerUser owner, EntityHeader org, EntityHeader user)
        {
            if (owner == null)
                return InvokeResult.FromError("Device owner is required.");

            if (EntityHeader.IsNullOrEmpty(org) || EntityHeader.IsNullOrEmpty(user))
                return InvokeResult.FromError("Organization and actor are required.");

            if (owner.Devices?.Count > 0)
                return InvokeResult.FromError("Device ownership must be assigned using the ownership operation.");

            if (!EntityHeader.IsNullOrEmpty(owner.OwnerOrganization) && owner.OwnerOrganization.Id != org.Id)
                return InvokeResult.FromError("Device owner organization does not match the current organization.");

            owner.OwnerOrganization = org;
            owner.IsPublic = false;
            owner.IsDeleted = false;
            owner.Password = null;
            owner.PasswordConfirm = null;
            owner.PasswordHash = null;
            return await _deviceOwnerRepo.AddUserAsync(owner);
        }

        public Task<InvokeResult<DeviceOwnerUser>> GetOwnerByIdAsync(string ownerId, EntityHeader org, EntityHeader user)
        {
            return GetAuthorizedOwnerAsync(() => _deviceOwnerRepo.FindByIdAsync(ownerId), org);
        }

        public Task<InvokeResult<DeviceOwnerUser>> GetOwnerByPhoneAsync(string phoneNumber, EntityHeader org, EntityHeader user)
        {
            return GetAuthorizedOwnerAsync(() => _deviceOwnerRepo.FindByPhoneNumberAsync(phoneNumber), org);
        }

        public Task<InvokeResult<DeviceOwnerUser>> GetOwnerByEmailAsync(string email, EntityHeader org, EntityHeader user)
        {
            return GetAuthorizedOwnerAsync(() => _deviceOwnerRepo.FindByEmailAsync(email), org);
        }

        public Task<InvokeResult<DeviceOwnerUser>> GetOwnerByNameAsync(string userName, EntityHeader org, EntityHeader user)
        {
            return GetAuthorizedOwnerAsync(() => _deviceOwnerRepo.FindByNameAsync(userName), org);
        }

        public async Task<InvokeResult> UpdateOwnerAsync(DeviceOwnerUser owner, EntityHeader org, EntityHeader user)
        {
            if (owner == null)
                return InvokeResult.FromError("Device owner is required.");

            var existing = await GetOwnerByIdAsync(owner.Id, org, user);
            if (!existing.Successful)
                return existing.ToInvokeResult();

            // Profile updates cannot establish device ownership, change login identity,
            // rewrite persisted audit/tenant fields, or set credentials.
            var stored = existing.Result;
            stored.FirstName = owner.FirstName;
            stored.LastName = owner.LastName;
            stored.EmailAddress = owner.EmailAddress;
            stored.Name = $"{stored.FirstName} {stored.LastName}".Trim();
            stored.LastUpdatedBy = user;
            stored.LastUpdatedDate = UtcTimestamp.Now;
            return await _deviceOwnerRepo.UpdateUserAsync(stored);
        }

        public async Task<ListResponse<DeviceOwnerUserSummary>> GetOwnersAsync(ListRequest listRequest, EntityHeader org, EntityHeader user)
        {
            if (EntityHeader.IsNullOrEmpty(org) || EntityHeader.IsNullOrEmpty(user))
                return ListResponse<DeviceOwnerUserSummary>.FromError("Organization and actor are required.");

            var response = await _deviceOwnerRepo.GetAllAsync(listRequest);
            if (!response.Successful)
                return response;

            // GetAllAsync returns summary projections without organization data. Resolve each
            // summary before returning it so organization boundaries remain enforced here.
            var authorized = new System.Collections.Generic.List<DeviceOwnerUserSummary>();
            foreach (var summary in response.Model)
            {
                var owner = await _deviceOwnerRepo.FindByIdAsync(summary.Id);
                if (owner != null && owner.IsDeleted != true && Same(owner.OwnerOrganization?.Id, org.Id))
                    authorized.Add(summary);
            }

            response.Model = authorized;
            response.RecordCount = authorized.Count;
            return response;
        }

        public async Task<ListResponse<DeviceOwnerUser>> GetOwnersForDeviceAsync(DeviceRepository deviceRepo, string deviceId, ListRequest listRequest, EntityHeader org, EntityHeader user)
        {
            var device = await GetAuthorizedDeviceAsync(deviceRepo, deviceId, org, user);
            if (!device.Successful)
                return ListResponse<DeviceOwnerUser>.FromError(device.Errors.FirstOrDefault()?.Message ?? "Device could not be loaded.");

            var response = await _deviceOwnerRepo.GetDeviceOwnersForDeviceAsync(deviceId, listRequest);
            if (!response.Successful) return response;

            // The repository searches device id across tenants; only return a matching
            // association for this exact repository and persisted current owner.
            response.Model = response.Model.Where(owner => owner != null && owner.IsDeleted != true &&
                Same(owner.OwnerOrganization?.Id, org.Id) &&
                Same(device.Result.DeviceOwner?.Id, owner.Id.ToString()) &&
                owner.Devices?.Any(association => MatchesDevice(association, device.Result)) == true)
                .Select(SafeOwnerResponse).ToArray();
            response.RecordCount = response.Model.Count();
            return response;
        }

        public async Task<InvokeResult<DeviceOwnerDevices[]>> GetDevicesForOwnerAsync(string ownerId, EntityHeader org, EntityHeader user)
        {
            var owner = await GetOwnerByIdAsync(ownerId, org, user);
            if (!owner.Successful)
                return InvokeResult<DeviceOwnerDevices[]>.FromInvokeResult(owner.ToInvokeResult());

            return InvokeResult<DeviceOwnerDevices[]>.Create(owner.Result.Devices?.ToArray() ?? Array.Empty<DeviceOwnerDevices>());
        }

        public async Task<InvokeResult> AssignOwnerToDeviceAsync(DeviceRepository deviceRepo, string deviceId, string ownerId, bool replaceExisting, EntityHeader org, EntityHeader user)
        {
            var ownerResult = await GetOwnerByIdAsync(ownerId, org, user);
            if (!ownerResult.Successful)
                return ownerResult.ToInvokeResult();

            var deviceResult = await GetAuthorizedDeviceAsync(deviceRepo, deviceId, org, user);
            if (!deviceResult.Successful)
                return deviceResult.ToInvokeResult();

            var device = deviceResult.Result;
            var owner = ownerResult.Result;

            DeviceOwnerUser previousOwnerToRemove = null;
            DeviceOwnerDevices previousAssociationToRemove = null;
            if (!EntityHeader.IsNullOrEmpty(device.DeviceOwner) && device.DeviceOwner.Id != owner.Id)
            {
                if (!replaceExisting)
                    return InvokeResult.FromError("Device is already owned.");

                var previousOwner = await _deviceOwnerRepo.FindByIdAsync(device.DeviceOwner.Id);
                if (previousOwner == null || previousOwner.IsDeleted == true || !Same(previousOwner.OwnerOrganization?.Id, org.Id))
                    return InvokeResult.FromError("The existing device owner must be reconciled before replacement.");

                var previousAssociation = previousOwner.Devices?.FirstOrDefault(item => MatchesDevice(item, device));
                // Retire the previous association only after the replacement is saved.
                if (previousAssociation != null)
                    previousAssociationToRemove = previousAssociation;
                previousOwnerToRemove = previousOwner;
            }

            var association = owner.Devices?.FirstOrDefault(item => MatchesDevice(item, device));
            if (association == null)
            {
                if (EntityHeader.IsNullOrEmpty(device.DeviceType))
                    return InvokeResult.FromError("Device type is required for ownership.");
                var deviceType = await _deviceTypeRepo.GetDeviceTypeAsync(device.DeviceType.Id);
                if (deviceType == null)
                    return InvokeResult.FromError("Device type could not be loaded.");
                association = new DeviceOwnerDevices
                {
                    Device = device.ToEntityHeader(),
                    DeviceId = device.DeviceId,
                    DeviceRepository = device.DeviceRepository,
                    Product = deviceType.Product
                };

                await _deviceOwnerRepo.AddOwnedDeviceAsync(org.Id, owner.Id, association);
            }
            else
            {
                association.Device = device.ToEntityHeader();
                association.DeviceId = device.DeviceId;
                association.DeviceRepository = device.DeviceRepository;
                await _deviceOwnerRepo.UpdateOwnedDeviceAsync(org.Id, owner.Id, association);
            }

            device.DeviceOwner = owner.ToEntityHeader();
            var update = await _deviceManager.UpdateDeviceAsync(deviceRepo, device, org, user);
            if (!update.Successful) return update.ToInvokeResult();

            if (previousAssociationToRemove != null)
                await _deviceOwnerRepo.RemoveOwnedDeviceAsync(org.Id, previousOwnerToRemove.Id, previousAssociationToRemove.Id);

            return update.ToInvokeResult();
        }

        public async Task<InvokeResult> RemoveOwnerFromDeviceAsync(DeviceRepository deviceRepo, string deviceId, string ownerId, EntityHeader org, EntityHeader user)
        {
            var ownerResult = await GetOwnerByIdAsync(ownerId, org, user);
            if (!ownerResult.Successful)
                return ownerResult.ToInvokeResult();

            var deviceResult = await GetAuthorizedDeviceAsync(deviceRepo, deviceId, org, user);
            if (!deviceResult.Successful)
                return deviceResult.ToInvokeResult();

            var owner = ownerResult.Result;
            var device = deviceResult.Result;
            var association = owner.Devices?.FirstOrDefault(item => MatchesDevice(item, device));
            if (!EntityHeader.IsNullOrEmpty(device.DeviceOwner) && device.DeviceOwner.Id == owner.Id)
            {
                device.DeviceOwner = null;
                var update = await _deviceManager.UpdateDeviceAsync(deviceRepo, device, org, user);
                if (!update.Successful) return update.ToInvokeResult();
            }

            // Allow cleanup of a stale association without clearing another owner's device.
            if (association != null)
                await _deviceOwnerRepo.RemoveOwnedDeviceAsync(org.Id, owner.Id, association.Id);

            return InvokeResult.Success;
        }

        public async Task<InvokeResult> DeleteOwnerAsync(string ownerId, EntityHeader org, EntityHeader user)
        {
            var ownerResult = await GetOwnerByIdAsync(ownerId, org, user);
            if (!ownerResult.Successful)
                return ownerResult.ToInvokeResult();

            var owner = ownerResult.Result;
            var associations = owner.Devices?.ToArray() ?? Array.Empty<DeviceOwnerDevices>();
            var repositories = new System.Collections.Generic.List<DeviceRepository>();
            // Validate all persisted links before making the first removal.
            foreach (var association in associations)
            {
                if (EntityHeader.IsNullOrEmpty(association.DeviceRepository) || EntityHeader.IsNullOrEmpty(association.Device))
                    return InvokeResult.FromError("An incomplete device association requires reconciliation before deleting the owner.");

                var repo = await _deviceRepositoryManager.GetDeviceRepositoryForDeviceUserAsync(association.DeviceRepository.Id, null, org, user);
                var device = await GetAuthorizedDeviceAsync(repo, association.Device.Id, org, user);
                if (!device.Successful) return device.ToInvokeResult();
                repositories.Add(repo);
            }
            for (var index = 0; index < associations.Length; index++)
            {
                var association = associations[index];
                var removeResult = await RemoveOwnerFromDeviceAsync(repositories[index], association.Device.Id, owner.Id, org, user);
                if (!removeResult.Successful)
                    return removeResult;
            }

            return await _deviceOwnerRepo.DeleteUserAsync(org.Id, owner.Id);
        }

        private static bool Same(string left, string right) =>
            !String.IsNullOrWhiteSpace(left) && String.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static bool MatchesDevice(DeviceOwnerDevices association, Device device) =>
            Same(association?.Device?.Id, device.Id.ToString()) &&
            Same(association.DeviceRepository?.Id, device.DeviceRepository?.Id);

        private async Task<InvokeResult<Device>> GetAuthorizedDeviceAsync(DeviceRepository repo, string deviceId, EntityHeader org, EntityHeader actor)
        {
            if (repo == null || repo.IsDeleted == true || EntityHeader.IsNullOrEmpty(org) || EntityHeader.IsNullOrEmpty(actor) ||
                !Same(repo.OwnerOrganization?.Id, org.Id))
                return InvokeResult<Device>.FromError("Device repository does not match the current organization.");

            var result = await _deviceManager.GetDeviceByIdAsync(repo, deviceId, org, actor);
            if (result == null || !result.Successful || result.Result == null || result.Result.IsDeleted == true ||
                !Same(result.Result.Id.ToString(), deviceId) ||
                !Same(result.Result.OwnerOrganization?.Id, org.Id) ||
                !Same(result.Result.DeviceRepository?.Id, repo.Id.ToString()))
                return InvokeResult<Device>.FromError("Device does not match the authorized repository and organization.");

            return result;
        }

        public static DeviceOwnerUser SafeOwnerResponse(DeviceOwnerUser owner) => new DeviceOwnerUser
        {
            Id = owner.Id, Key = owner.Key, Name = owner.Name, UserName = owner.UserName,
            FirstName = owner.FirstName, LastName = owner.LastName, EmailAddress = owner.EmailAddress,
            PhoneNumber = owner.PhoneNumber, IsAnonymous = owner.IsAnonymous,
            OwnerOrganization = owner.OwnerOrganization, OwnerUser = owner.OwnerUser,
            Devices = owner.Devices?.ToList() ?? new System.Collections.Generic.List<DeviceOwnerDevices>(),
            CurrentRepo = owner.CurrentRepo, CurrentDevice = owner.CurrentDevice,
            CurrentDeviceConfig = owner.CurrentDeviceConfig, CurrentDeviceId = owner.CurrentDeviceId,
            HomePage = owner.HomePage, MobileHomePage = owner.MobileHomePage,
            CreatedBy = owner.CreatedBy, CreationDate = owner.CreationDate,
            LastUpdatedBy = owner.LastUpdatedBy, LastUpdatedDate = owner.LastUpdatedDate
        };

        private async Task<InvokeResult<DeviceOwnerUser>> GetAuthorizedOwnerAsync(Func<Task<DeviceOwnerUser>> loader, EntityHeader org)
        {
            if (EntityHeader.IsNullOrEmpty(org))
                return InvokeResult<DeviceOwnerUser>.FromError("Organization is required.");

            var owner = await loader();
            if (owner == null || owner.IsDeleted == true)
                return InvokeResult<DeviceOwnerUser>.FromError("Device owner could not be found.");

            if (!Same(owner.OwnerOrganization?.Id, org.Id))
                return InvokeResult<DeviceOwnerUser>.FromError("Device owner organization does not match the current organization.");

            return InvokeResult<DeviceOwnerUser>.Create(owner);
        }
    }
}
