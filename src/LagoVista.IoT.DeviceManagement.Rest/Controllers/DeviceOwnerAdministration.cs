using LagoVista.AspNetCore.Identity.Managers;
using LagoVista.Core.Exceptions;
using LagoVista.Core.Models;
using LagoVista.UserAdmin.Interfaces.Repos.Orgs;
using LagoVista.UserAdmin.Models.Users;
using Microsoft.AspNetCore.Identity;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.Rest.Controllers
{
    internal static class DeviceOwnerAdministration
    {
        private static bool Same(string left, string right) =>
            !String.IsNullOrWhiteSpace(left) && String.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        internal static async Task RequireAdminAsync(ClaimsPrincipal principal, EntityHeader org, EntityHeader actor,
            UserManager<AppUser> users, IOrgUserRepo memberships)
        {
            if (EntityHeader.IsNullOrEmpty(org) || EntityHeader.IsNullOrEmpty(actor) ||
                principal?.Identity is not ClaimsIdentity identity || !identity.IsAuthenticated ||
                identity.AuthenticationType == "APIToken" ||
                !Same(identity.FindFirst(ClaimsFactory.CurrentOrgId)?.Value, org.Id) ||
                !Same(identity.FindFirst(ClaimsFactory.CurrentUserId)?.Value, actor.Id) ||
                principal.FindAll(ClaimsFactory.Anonymous).Any(c => !String.Equals(c.Value, "False", StringComparison.OrdinalIgnoreCase)) ||
                principal.FindAll(ClaimsFactory.IsUserDevice).Any(c => !String.Equals(c.Value, "False", StringComparison.OrdinalIgnoreCase)) ||
                principal.FindAll(ClaimsFactory.IdentityStage).Any(c => c.Value != ClaimsFactory.RegisteredIdentityStage) ||
                principal.FindAll(ClaimsFactory.Logintype).Any(c => c.Value != nameof(AppUser) && c.Value != LoginTypes.AppUser.ToString()))
                throw new NotAuthorizedException("An active organization administrator is required.");

            var user = await users.FindByIdAsync(actor.Id);
            if (user == null || user.IsDeleted == true || user.IsAccountDisabled || user.IsAnonymous ||
                user.IsUserDevice || user.IsRuntimeuser || !user.EmailConfirmed || user.LoginType != LoginTypes.AppUser ||
                !Same(user.Id.ToString(), actor.Id) || !Same(user.CurrentOrganization?.Id.ToString(), org.Id))
                throw new NotAuthorizedException("An active organization administrator is required.");

            var membership = await memberships.GetOrgUserAsync(org.Id, actor.Id);
            if (membership == null || !membership.IsOrgAdmin ||
                !Same(membership.OrgId.ToString(), org.Id) || !Same(membership.UserId.ToString(), actor.Id))
                throw new NotAuthorizedException("An active organization administrator is required.");
        }
    }
}
