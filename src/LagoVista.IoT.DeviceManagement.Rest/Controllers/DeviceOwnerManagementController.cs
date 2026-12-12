using LagoVista.Core;
using LagoVista.Core.Models.UIMetaData;
using LagoVista.Core.Validation;
using LagoVista.IoT.DeviceManagement.Core;
using LagoVista.IoT.DeviceManagement.Core.Managers;
using LagoVista.IoT.Logging.Loggers;
using LagoVista.IoT.Web.Common.Attributes;
using LagoVista.IoT.Web.Common.Controllers;
using LagoVista.UserAdmin.Models.Users;
using LagoVista.UserAdmin.Interfaces.Repos.Orgs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Rest.Controllers
{
    [Authorize]
    [ConfirmedUser]
    public class DeviceOwnerManagementController : LagoVistaBaseController
    {
        private readonly IDeviceOwnerManager _deviceOwnerManager;
        private readonly IDeviceRepositoryManager _deviceRepositoryManager;
        private readonly IOrgUserRepo _memberships;
        private readonly UserManager<AppUser> _users;

        public DeviceOwnerManagementController(IDeviceOwnerManager deviceOwnerManager,
                                               IDeviceRepositoryManager deviceRepositoryManager,
                                               UserManager<AppUser> userManager,
                                               IAdminLogger logger, IOrgUserRepo memberships) : base(userManager, logger)
        {
            _memberships = memberships ?? throw new ArgumentNullException(nameof(memberships));
            _users = userManager ?? throw new ArgumentNullException(nameof(userManager));
            _deviceOwnerManager = deviceOwnerManager ?? throw new ArgumentNullException(nameof(deviceOwnerManager));
            _deviceRepositoryManager = deviceRepositoryManager ?? throw new ArgumentNullException(nameof(deviceRepositoryManager));
        }

        private Task RequireAdminAsync() => DeviceOwnerAdministration.RequireAdminAsync(User, OrgEntityHeader, UserEntityHeader, _users, _memberships);

        [OrgAdmin]
        [HttpGet("/api/deviceowners")]
        public async Task<ListResponse<DeviceOwnerUserSummary>> GetOwnersAsync()
        {
            await RequireAdminAsync();
            return await _deviceOwnerManager.GetOwnersAsync(GetListRequestFromHeader(), OrgEntityHeader, UserEntityHeader);
        }

        [OrgAdmin]
        [HttpGet("/api/deviceowner/{id}")]
        public async Task<InvokeResult<DeviceOwnerUser>> GetOwnerAsync(string id)
        {
            await RequireAdminAsync();
            var result = await _deviceOwnerManager.GetOwnerByIdAsync(id, OrgEntityHeader, UserEntityHeader);
            return result.Successful && result.Result != null
                ? InvokeResult<DeviceOwnerUser>.Create(DeviceOwnerManager.SafeOwnerResponse(result.Result)) : result;
        }

        [OrgAdmin]
        [HttpGet("/api/deviceowner/{id}/devices")]
        public async Task<InvokeResult<DeviceOwnerDevices[]>> GetOwnerDevicesAsync(string id)
        {
            await RequireAdminAsync();
            return await _deviceOwnerManager.GetDevicesForOwnerAsync(id, OrgEntityHeader, UserEntityHeader);
        }

        [OrgAdmin]
        [HttpPost("/api/deviceowner")]
        public async Task<InvokeResult> CreateOwnerAsync([FromBody] DeviceOwnerUser owner)
        {
            await RequireAdminAsync();
            if (owner == null) return InvokeResult.FromError("Device owner is required.");
            if (!LagoVista.Core.Models.EntityHeader.IsNullOrEmpty(owner.OwnerOrganization) && owner.OwnerOrganization.Id != OrgEntityHeader.Id)
                return InvokeResult.FromError("Device owner organization does not match the current organization.");
            var safeOwner = new DeviceOwnerUser
            {
                Key = owner.Key, Name = owner.Name, UserName = owner.UserName,
                FirstName = owner.FirstName, LastName = owner.LastName, EmailAddress = owner.EmailAddress,
                PhoneNumber = owner.PhoneNumber,
                OwnerOrganization = OrgEntityHeader, OwnerUser = UserEntityHeader,
                CreatedBy = UserEntityHeader, LastUpdatedBy = UserEntityHeader,
                CreationDate = UtcTimestamp.Now, LastUpdatedDate = UtcTimestamp.Now
            };
            return await _deviceOwnerManager.CreateOwnerAsync(safeOwner, OrgEntityHeader, UserEntityHeader);
        }

        [OrgAdmin]
        [HttpPut("/api/deviceowner")]
        public async Task<InvokeResult> UpdateOwnerAsync([FromBody] DeviceOwnerUser owner)
        {
            await RequireAdminAsync();
            return await _deviceOwnerManager.UpdateOwnerAsync(owner, OrgEntityHeader, UserEntityHeader);
        }

        [OrgAdmin]
        [HttpDelete("/api/deviceowner/{id}")]
        public async Task<InvokeResult> DeleteOwnerAsync(string id)
        {
            await RequireAdminAsync();
            return await _deviceOwnerManager.DeleteOwnerAsync(id, OrgEntityHeader, UserEntityHeader);
        }

        [OrgAdmin]
        [HttpPost("/api/devices/{deviceRepoId}/device/{deviceId}/owner/{ownerId}")]
        public async Task<InvokeResult> AssignOwnerAsync(string deviceRepoId, string deviceId, string ownerId, bool replaceExisting = false)
        {
            await RequireAdminAsync();
            var repo = await _deviceRepositoryManager.GetDeviceRepositoryForDeviceUserAsync(deviceRepoId, null, OrgEntityHeader, UserEntityHeader);
            return await _deviceOwnerManager.AssignOwnerToDeviceAsync(repo, deviceId, ownerId, replaceExisting, OrgEntityHeader, UserEntityHeader);
        }

        [OrgAdmin]
        [HttpDelete("/api/devices/{deviceRepoId}/device/{deviceId}/owner/{ownerId}")]
        public async Task<InvokeResult> RemoveOwnerAsync(string deviceRepoId, string deviceId, string ownerId)
        {
            await RequireAdminAsync();
            var repo = await _deviceRepositoryManager.GetDeviceRepositoryForDeviceUserAsync(deviceRepoId, null, OrgEntityHeader, UserEntityHeader);
            return await _deviceOwnerManager.RemoveOwnerFromDeviceAsync(repo, deviceId, ownerId, OrgEntityHeader, UserEntityHeader);
        }

        [OrgAdmin]
        [HttpGet("/api/deviceowner/factory")]
        public async Task<DetailResponse<DeviceOwnerUser>> CreateOwnerFactory()
        {
            await RequireAdminAsync();
            return DetailResponse<DeviceOwnerUser>.Create();
        }
    }
}
