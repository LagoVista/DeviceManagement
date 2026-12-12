using LagoVista.AspNetCore.Identity.Managers;
using LagoVista.Core.Models;
using LagoVista.IoT.DeviceManagement.Core;
using LagoVista.IoT.DeviceManagement.Core.Managers;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.UserAdmin.Interfaces.Repos.Account;
using LagoVista.UserAdmin.Models.Orgs;
using LagoVista.UserAdmin.Models.Users;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Rest.Controllers
{
    public sealed record DeviceOwnerSession(string ActorId, string OrganizationId, string RepositoryId, string DeviceId,
        string DeviceSerial, string ConfigurationId, bool Anonymous)
    {
        public static DeviceOwnerSession Read(ClaimsPrincipal principal)
        {
            if (principal?.Identity is not ClaimsIdentity identity || !identity.IsAuthenticated) return null;
            string Claim(string type)
            {
                var claims = principal.FindAll(type).ToArray();
                return claims.Length == 1 && identity.Claims.Contains(claims[0]) ? claims[0].Value : null;
            }
            if (Claim(ClaimsFactory.Logintype) != nameof(DeviceOwnerUser) ||
                !Boolean.TryParse(Claim(ClaimsFactory.Anonymous), out var anonymous)) return null;
            var actor = Claim(ClaimsFactory.CurrentUserId);
            var org = Claim(ClaimsFactory.CurrentOrgId);
            var repo = Claim(ClaimsFactory.DeviceRepoId);
            var device = Claim(ClaimsFactory.DeviceUniqueId);
            var serial = Claim(ClaimsFactory.DeviceId);
            var config = Claim(ClaimsFactory.DeviceConfigId);
            if (new[] { actor, org, repo, device, serial, config }.Any(String.IsNullOrWhiteSpace)) return null;
            return new DeviceOwnerSession(actor, org, repo, device, serial, config, anonymous);
        }

        public static bool Same(string left, string right) =>
            !String.IsNullOrWhiteSpace(left) && String.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        public static bool MatchesDevice(DeviceRepository repo, Device device, string orgId, string repoId, string deviceId) =>
            repo != null && repo.IsDeleted != true && device != null && device.IsDeleted != true &&
            Same(repo.Id.ToString(), repoId) && Same(repo.OwnerOrganization?.Id, orgId) &&
            Same(device.Id.ToString(), deviceId) && Same(device.OwnerOrganization?.Id, orgId) &&
            Same(device.DeviceRepository?.Id, repoId);

        public static bool MatchesOwner(DeviceOwnerUser owner, DeviceRepository repo, Device device) =>
            owner != null && !owner.IsAnonymous && owner.IsDeleted != true &&
            Same(owner.OwnerOrganization?.Id, repo.OwnerOrganization?.Id) &&
            Same(device.DeviceOwner?.Id, owner.Id.ToString()) &&
            owner.Devices?.Any(x => Same(x.Device?.Id, device.Id.ToString()) &&
                Same(x.DeviceRepository?.Id, repo.Id.ToString())) == true;

        public async Task<DeviceOwnerContext> LoadAsync(IDeviceRepositoryManager repositories, IDeviceManager devices,
            IDeviceOwnerRepo owners)
        {
            var org = EntityHeader.Create(OrganizationId, "Device organization");
            var actor = EntityHeader.Create(ActorId, "Device owner session");
            var repo = await repositories.GetDeviceRepositoryForDeviceUserAsync(RepositoryId, null, org, actor);
            if (repo == null || repo.IsDeleted == true || !Same(repo.OwnerOrganization?.Id, OrganizationId) ||
                !Same(repo.Id.ToString(), RepositoryId)) return null;
            var result = await devices.GetDeviceByIdAsync(repo, DeviceId, org, actor);
            var device = result?.Result;
            if (result?.Successful != true || !MatchesDevice(repo, device, OrganizationId, RepositoryId, DeviceId) ||
                !Same(device.DeviceId, DeviceSerial) || !Same(device.DeviceConfiguration?.Id, ConfigurationId)) return null;
            if (Anonymous)
                return EntityHeader.IsNullOrEmpty(device.DeviceOwner) ? new DeviceOwnerContext(this, repo, device, null) : null;
            if (!Same(device.DeviceOwner?.Id, ActorId)) return null;
            var owner = await owners.FindByIdAsync(ActorId);
            return MatchesOwner(owner, repo, device) ? new DeviceOwnerContext(this, repo, device, owner) : null;
        }

        public static DeviceOwnerUser Response(DeviceOwnerUser owner, DeviceRepository repo, Device device)
        {
            var response = DeviceOwnerManager.SafeOwnerResponse(owner);
            response.CurrentDevice = device.ToEntityHeader();
            response.CurrentDeviceId = device.DeviceId;
            response.CurrentRepo = repo.ToEntityHeader();
            response.CurrentDeviceConfig = device.DeviceConfiguration;
            response.OwnerOrganization = repo.OwnerOrganization;
            return response;
        }

        public static AppUser PrincipalUser(DeviceOwnerUser owner)
        {
            var user = owner.ToAppUser();
            user.Id = owner.Id;
            user.IsAnonymous = owner.IsAnonymous;
            user.EmailConfirmed = true;
            user.PhoneNumberConfirmed = !owner.IsAnonymous;
            user.SecurityStamp = Guid.NewGuid().ToString();
            user.CurrentOrganization = new OrganizationSummary { Id = owner.OwnerOrganization.Id, Name = owner.OwnerOrganization.Text, Namespace = "deviceownerorg" };
            return user;
        }
    }

    public sealed record DeviceOwnerContext(DeviceOwnerSession Session, DeviceRepository Repository, Device Device, DeviceOwnerUser Owner);
}
