using LagoVista.AspNetCore.Identity.Managers;
using LagoVista.Core;
using LagoVista.Core.Models;
using LagoVista.Core.Validation;
using LagoVista.IoT.DeviceManagement.Core;
using LagoVista.IoT.DeviceManagement.Core.Managers;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.UserAdmin.Interfaces.Managers;
using LagoVista.UserAdmin.Interfaces.Repos.Orgs;
using LagoVista.UserAdmin.Models.Orgs;
using LagoVista.UserAdmin.Models.Users;
using Microsoft.AspNetCore.Identity;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Rest.Controllers
{
    // Only the two device-user provisioning endpoints use this workflow. Ordinary device,
    // manufacturing and internal provisioning operations retain their existing contracts.
    public sealed class DeviceUserProvisioning
    {
        private readonly IDeviceRepositoryManager _repositories;
        private readonly IDeviceManager _devices;
        private readonly IOrganizationManager _organizations;
        private readonly UserManager<AppUser> _users;
        private readonly IOrgUserRepo _memberships;

        public DeviceUserProvisioning(IDeviceRepositoryManager repositories, IDeviceManager devices,
            IOrganizationManager organizations, UserManager<AppUser> users, IOrgUserRepo memberships)
        {
            _repositories = repositories;
            _devices = devices;
            _organizations = organizations;
            _users = users;
            _memberships = memberships;
        }

        private static bool Same(string left, string right) =>
            !String.IsNullOrWhiteSpace(left) && String.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static bool IsActive(AppUser user) =>
            user != null && user.IsDeleted != true && !user.IsAccountDisabled && !user.IsAnonymous &&
            user.EmailConfirmed && user.LoginType == LoginTypes.AppUser;

        // Retain the established response type without returning persisted Identity or MFA secrets.
        private static AppUser ProvisionedUserResponse(AppUser user) => new AppUser
        {
            Id = user.Id,
            Name = user.Name,
            FirstName = user.FirstName,
            LastName = user.LastName,
            UserName = user.UserName,
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            EmailConfirmed = user.EmailConfirmed,
            PhoneNumberConfirmed = user.PhoneNumberConfirmed,
            LoginType = user.LoginType,
            IsUserDevice = user.IsUserDevice,
            CurrentOrganization = user.CurrentOrganization,
            OwnerOrganization = user.OwnerOrganization,
            OwnerUser = user.OwnerUser,
            PrimaryDevice = user.PrimaryDevice,
            DeviceConfiguration = user.DeviceConfiguration,
            DeviceRepo = user.DeviceRepo,
            ProfileImage = user.ProfileImage,
            CreatedBy = user.CreatedBy,
            CreationDate = user.CreationDate,
            LastUpdatedBy = user.LastUpdatedBy,
            LastUpdatedDate = user.LastUpdatedDate
        };

        private async Task<OrgUser> GetMembershipAsync(EntityHeader org, string userId)
        {
            var member = await _memberships.GetOrgUserAsync(org.Id, userId);
            return member != null && Same(member.OrgId.ToString(), org.Id) && Same(member.UserId.ToString(), userId)
                ? member : null;
        }

        public async Task<InvokeResult<AppUser>> ProvisionAsync(ClaimsPrincipal principal, EntityHeader org, EntityHeader actor,
            string routeRepoId, DeviceUserRegistrationRequest request, bool replace, bool clientApp)
        {
            if (EntityHeader.IsNullOrEmpty(org) || EntityHeader.IsNullOrEmpty(actor) || principal == null)
                return InvokeResult<AppUser>.FromError("Device-user provisioning is not authorized.");

            // Do not combine claims from different identities. The legacy APIToken handler
            // supplies instance and service-user claims on its authenticated identity.
            var identity = principal.Identities.FirstOrDefault(i => i.IsAuthenticated &&
                (clientApp ? i.AuthenticationType == "APIToken" : i.AuthenticationType != "APIToken") &&
                Same(i.FindFirst(ClaimsFactory.CurrentUserId)?.Value, actor.Id) &&
                Same(i.FindFirst(ClaimsFactory.CurrentOrgId)?.Value, org.Id));
            if (identity == null)
                return InvokeResult<AppUser>.FromError("Device-user provisioning is not authorized.");

            var instanceId = clientApp ? identity.FindFirst(ClaimsFactory.InstanceId)?.Value : null;
            if (clientApp ? String.IsNullOrWhiteSpace(instanceId) : String.IsNullOrWhiteSpace(routeRepoId))
                return InvokeResult<AppUser>.FromError("An authorized repository or deployment instance is required.");

            var caller = await _users.FindByIdAsync(actor.Id);
            if (!IsActive(caller) || !Same(caller.Id.ToString(), actor.Id) || caller.IsUserDevice ||
                !Same(caller.CurrentOrganization?.Id.ToString(), org.Id))
                return InvokeResult<AppUser>.FromError("Device-user provisioning is not authorized.");

            var member = await GetMembershipAsync(org, actor.Id);
            if (member == null || (clientApp
                ? !caller.IsRuntimeuser || !Same(caller.OwnerOrganization?.Id, org.Id)
                : caller.IsRuntimeuser || !member.IsOrgAdmin))
                return InvokeResult<AppUser>.FromError("Device-user provisioning is not authorized.");

            if (request?.Device == null || String.IsNullOrWhiteSpace(request.Email) ||
                String.IsNullOrWhiteSpace(request.Device.DeviceId))
                return InvokeResult<AppUser>.FromError("A device and email are required.");

            var bodyRepoId = request.Device.DeviceRepository?.Id;
            if (!clientApp && !String.IsNullOrWhiteSpace(bodyRepoId) && !Same(bodyRepoId, routeRepoId))
                return InvokeResult<AppUser>.FromError("The device repository does not match the route.");

            // The repository manager checks the persisted owner and instance before any secret retrieval.
            var repo = await _repositories.GetDeviceRepositoryForDeviceUserAsync(
                clientApp ? bodyRepoId : routeRepoId, instanceId, org, actor);
            if (repo == null || repo.IsDeleted == true || !Same(repo.OwnerOrganization?.Id, org.Id) ||
                (!String.IsNullOrWhiteSpace(bodyRepoId) && !Same(repo.Id.ToString(), bodyRepoId)) ||
                (clientApp ? !Same(repo.Instance?.Id, instanceId) : !Same(repo.Id.ToString(), routeRepoId)))
                return InvokeResult<AppUser>.FromError("The device repository is not authorized.");

            var device = request.Device;
            var scopedEmail = $"{repo.Id}-{request.Email.Trim()}";
            device.OwnerOrganization = org;
            device.DeviceRepository = EntityHeader.Create(repo.Id, repo.Name);
            device.LastUpdatedBy = actor;

            var existingResult = await _devices.GetDeviceByDeviceIdAsync(repo, device.DeviceId, org, actor);
            if (existingResult != null && !existingResult.Successful)
                return InvokeResult<AppUser>.FromInvokeResult(existingResult.ToInvokeResult());
            if (existingResult != null && existingResult.Result == null)
                return InvokeResult<AppUser>.FromError("Device lookup returned an unexpected result.");

            var existing = existingResult?.Result;
            if (existing != null)
            {
                if (!replace)
                    return InvokeResult<AppUser>.FromError("The device already exists.");
                // Replacement is not a second account creation or a credential reset.
                // Unassigned/foreign devices need a separately authorized ownership operation.
                if (existing.IsDeleted == true || !Same(existing.OwnerOrganization?.Id, org.Id) ||
                    !Same(existing.DeviceRepository?.Id, repo.Id.ToString()) ||
                    EntityHeader.IsNullOrEmpty(existing.OwnerUser))
                    return InvokeResult<AppUser>.FromError("Existing device has no eligible device-user binding.");

                var owner = await _users.FindByIdAsync(existing.OwnerUser.Id);
                if (!IsActive(owner) || !owner.IsUserDevice || owner.IsRuntimeuser ||
                    owner.IsSystemAdmin || owner.IsOrgAdmin || owner.IsAppBuilder ||
                    !Same(owner.Id.ToString(), existing.OwnerUser.Id) ||
                    !Same(owner.CurrentOrganization?.Id.ToString(), org.Id) ||
                    !Same(owner.UserName, scopedEmail) || !Same(owner.PrimaryDevice?.Id, existing.Id.ToString()) ||
                    !Same(owner.DeviceRepo?.Id, repo.Id.ToString()) ||
                    await GetMembershipAsync(org, owner.Id.ToString()) == null)
                    return InvokeResult<AppUser>.FromError("Existing device-user identity does not match this request.");

                device.Id = existing.Id;
                device.OwnerUser = existing.OwnerUser;
                var replacement = await _devices.ReplaceDeviceForUserAsync(repo, device, existing.Id.ToString(),
                    owner.Id.ToString(), org, actor);
                if (!replacement.Successful)
                    return InvokeResult<AppUser>.FromInvokeResult(replacement.ToInvokeResult());
                return InvokeResult<AppUser>.Create(ProvisionedUserResponse(owner));
            }

            var currentOrg = await _organizations.GetOrganizationAsync(org.Id, org, actor);
            if (currentOrg == null || !Same(currentOrg.Id.ToString(), org.Id))
                return InvokeResult<AppUser>.FromError("Organization is not available.");

            var userId = Guid.NewGuid().ToId();
            // Allocate both identifiers on the server. Always use create-only for a new account,
            // even if the caller set replace=true; a concurrent insert must not become a replacement.
            device.Id = Guid.NewGuid().ToId();
            var createdDeviceId = device.Id.ToString();
            device.OwnerUser = EntityHeader.Create(userId, request.Email);
            device.DevicePinSecureid = null;
            var add = await _devices.AddDeviceAsync(repo, device, false, org, actor);
            if (!add.Successful)
                return InvokeResult<AppUser>.FromInvokeResult(add.ToInvokeResult());
            var created = add.Result;
            if (created == null || !Same(created.Id.ToString(), createdDeviceId) ||
                !Same(created.OwnerUser?.Id, userId) || !Same(created.OwnerOrganization?.Id, org.Id) ||
                !Same(created.DeviceRepository?.Id, repo.Id.ToString()))
                return InvokeResult<AppUser>.FromError("Device creation returned an unexpected identity; manual reconciliation is required.");

            var stamp = UtcTimestamp.Now;
            var appUser = new AppUser
            {
                Id = userId,
                FirstName = request.FirstName,
                LastName = request.LastName,
                CurrentOrganization = currentOrg.CreateSummary(),
                Email = scopedEmail,
                PhoneNumber = request.PhoneNumber,
                UserName = scopedEmail,
                EmailConfirmed = true,
                PhoneNumberConfirmed = true,
                IsAppBuilder = false,
                IsOrgAdmin = false,
                IsSystemAdmin = false,
                IsRuntimeuser = false,
                IsUserDevice = true,
                PrimaryDevice = EntityHeader.Create(created.Id, created.DeviceId),
                DeviceConfiguration = EntityHeader.Create(created.DeviceConfiguration.Id, created.DeviceConfiguration.Text),
                DeviceRepo = EntityHeader.Create(repo.Id, repo.Name),
                OwnerOrganization = org,
                OwnerUser = actor,
                CreatedBy = actor,
                LastUpdatedBy = actor,
                CreationDate = stamp,
                LastUpdatedDate = stamp,
                ProfileImage = new ImageDetails
                {
                    Width = 128,
                    Height = 128,
                    ImageUrl = "https://bytemaster.blob.core.windows.net/userprofileimages/watermark.png",
                    Id = "b78ca749a1e64ce59df4aa100050dcc7"
                }
            };

            // Compensate only definite failures and only the newly created device ID.
            // Exceptions with an uncertain commit outcome are deliberately not destructive.
            var createUser = await _users.CreateAsync(appUser, request.Password);
            if (!createUser.Succeeded)
            {
                var cleanup = await _devices.DeleteDeviceAsync(repo, createdDeviceId, org, actor);
                if (!cleanup.Successful)
                    return InvokeResult<AppUser>.FromError("Account creation failed and the new device requires cleanup.");
                return InvokeResult<AppUser>.FromError(createUser.Errors.FirstOrDefault()?.Description ?? "Account creation failed.");
            }

            var enrollment = await _organizations.AddUserToOrgAsync(org.Id, appUser.Id, org, actor);
            if (!enrollment.Successful)
            {
                // Do not remove an account if the membership write may have succeeded.
                if (await GetMembershipAsync(org, userId) != null)
                    return InvokeResult<AppUser>.FromError("Membership outcome requires reconciliation; the device was retained.");
                var removeUser = await _users.DeleteAsync(appUser);
                if (!removeUser.Succeeded)
                    return InvokeResult<AppUser>.FromError("Membership failed and the new account and device require cleanup.");
                var cleanup = await _devices.DeleteDeviceAsync(repo, createdDeviceId, org, actor);
                if (!cleanup.Successful)
                    return InvokeResult<AppUser>.FromError("Membership failed and the new device requires cleanup.");
                return InvokeResult<AppUser>.FromInvokeResult(enrollment);
            }

            return InvokeResult<AppUser>.Create(ProvisionedUserResponse(appUser));
        }
    }
}
