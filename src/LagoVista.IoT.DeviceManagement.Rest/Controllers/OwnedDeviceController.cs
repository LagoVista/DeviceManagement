// --- BEGIN CODE INDEX META (do not edit) ---
// ContentHash: 0a1d6189f1634e4102bed323ce60fc44bdc4ebe76f942039965c1f287de5e7be
// IndexVersion: 2
// --- END CODE INDEX META ---
using LagoVista.Core.Models;
using LagoVista.Core;
using LagoVista.Core.Validation;
using LagoVista.IoT.DeviceManagement.Core;
using LagoVista.IoT.DeviceManagement.Core.Managers;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.IoT.Logging.Loggers;
using LagoVista.IoT.Web.Common.Controllers;
using LagoVista.UserAdmin.Models.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Http;
using LagoVista.Core.Exceptions;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using System.Linq;
using System.Collections.Generic;
using LagoVista.UserAdmin.Models.Orgs;
using System.Text.RegularExpressions;
using LagoVista.UserAdmin.Interfaces.Repos.Account;
using LagoVista.UserAdmin.Interfaces.Managers;
using LagoVista.IoT.DeviceAdmin.Interfaces.Repos;
using LagoVista.IoT.DeviceManagement.Core.Interfaces;
using LagoVista.Core.Models.UIMetaData;

namespace LagoVista.IoT.DeviceManagement.Rest.Controllers
{

    [AllowAnonymous]
    public class OwnedDeviceLoginController : Controller
    {
        private readonly IDeviceRepositoryManager _repoManager;
        private readonly SignInManager<AppUser> _signInManager;
        private readonly IDeviceManager _deviceManager;
        private readonly IAdminLogger _adminLogger;
        private readonly IDeviceOwnerRepo _deviceOwnerRepo;
        private readonly ISmsSender _smsSender;
        private readonly IDeviceConfigHelper _deviceConfigHelper;

        public OwnedDeviceLoginController(IDeviceRepositoryManager repoManager, ISmsSender smsSender, IDeviceConfigHelper deviceConfigHelper, IDeviceOwnerRepo deviceOwnerRepo, IAdminLogger adminLogger, IDeviceManager deviceManager, SignInManager<AppUser> signInManager)
        {
            _signInManager = signInManager ?? throw new ArgumentNullException(nameof(signInManager));
            _repoManager = repoManager ?? throw new ArgumentNullException(nameof(repoManager));
            _adminLogger = adminLogger ?? throw new ArgumentNullException(nameof(adminLogger));
            _deviceManager = deviceManager ?? throw new ArgumentNullException(nameof(deviceManager));
            _deviceOwnerRepo = deviceOwnerRepo ?? throw new ArgumentNullException(nameof(deviceOwnerRepo));
            _smsSender = smsSender ?? throw new ArgumentNullException(nameof(smsSender));
            _deviceConfigHelper = deviceConfigHelper ?? throw new ArgumentNullException(nameof(deviceConfigHelper));
        }

        [HttpGet("/api/device/{orgid}/{devicerepoid}/{id}/{pin}/view")]
        public async Task<InvokeResult<Device>> GetDeviceWithPineAsync(string orgId, string devicerepoid, string id, string pin)
        {
            Response.Headers.CacheControl = "no-store";
            if (String.IsNullOrWhiteSpace(pin)) return InvokeResult<Device>.FromError("Invalid PIN.");
            var org = EntityHeader.Create(orgId, "PIN Device Access");
            var user = EntityHeader.Create(Guid.Empty.ToId(), "PIN Device Access");
            var repo = await _repoManager.GetDeviceRepositoryWithSecretsAsync(devicerepoid, org, user, pin);
            if (repo == null || repo.IsDeleted == true || !DeviceOwnerSession.Same(repo.OwnerOrganization?.Id, orgId) ||
                !DeviceOwnerSession.Same(repo.Id.ToString(), devicerepoid))
                return InvokeResult<Device>.FromError("Device is not available.");
            var result = await _deviceManager.GetDeviceByIdWithPinAsync(repo, id, pin, org, user);
            return result?.Successful == true && DeviceOwnerSession.MatchesDevice(repo, result.Result, orgId, devicerepoid, id)
                ? result : InvokeResult<Device>.FromError("Device is not available.");
        }

        [HttpGet("/api/device/{orgid}/{devicerepoid}/{id}/{pin}/signin")]
        public async Task<InvokeResult<DeviceOwnerUser>> GetDeviceUserAsync(string orgId, string devicerepoid, string id, string pin)
        {
            Response.Headers.CacheControl = "no-store";
            if (String.IsNullOrWhiteSpace(pin)) return InvokeResult<DeviceOwnerUser>.FromError("Invalid PIN.");
            var org = EntityHeader.Create(orgId, "PIN Device Access");
            var actor = EntityHeader.Create(Guid.Empty.ToId(), "PIN Device Access");
            var repo = await _repoManager.GetDeviceRepositoryWithSecretsAsync(devicerepoid, org, actor, pin);
            if (repo == null || repo.IsDeleted == true || !DeviceOwnerSession.Same(repo.OwnerOrganization?.Id, orgId) ||
                !DeviceOwnerSession.Same(repo.Id.ToString(), devicerepoid))
                return InvokeResult<DeviceOwnerUser>.FromError("Device is not available.");
            var result = await _deviceManager.GetDeviceByIdWithPinAsync(repo, id, pin, org, actor);
            var device = result?.Result;
            if (result?.Successful != true || !DeviceOwnerSession.MatchesDevice(repo, device, orgId, devicerepoid, id) ||
                EntityHeader.IsNullOrEmpty(device.DeviceConfiguration))
                return InvokeResult<DeviceOwnerUser>.FromError("Device is not available.");

            DeviceOwnerUser owner;
            if (!EntityHeader.IsNullOrEmpty(device.DeviceOwner))
            {
                owner = await _deviceOwnerRepo.FindByIdAsync(device.DeviceOwner.Id);
                if (!DeviceOwnerSession.MatchesOwner(owner, repo, device))
                    return InvokeResult<DeviceOwnerUser>.FromError("Device ownership must be reconciled.");
            }
            else
            {
                owner = new DeviceOwnerUser { FirstName = "ANONYMOUS", LastName = "ANONYMOUS", UserName = "ANONYMOUS",
                    EmailAddress = "ANONYMOUS@ANONYMOUS.NET", IsAnonymous = true, OwnerOrganization = repo.OwnerOrganization };
            }
            var response = DeviceOwnerSession.Response(owner, repo, device);
            var pages = await _deviceConfigHelper.GetHomePagesAsync(device.DeviceConfiguration.Id, repo.OwnerOrganization, actor);
            response.HomePage = pages.CustomPage;
            response.MobileHomePage = pages.CustomMobilePage;
            await _signInManager.SignOutAsync();
            await _signInManager.SignInAsync(DeviceOwnerSession.PrincipalUser(response), false);
            return InvokeResult<DeviceOwnerUser>.Create(response);
        }



        [HttpGet("/api/deviceowner/phone/{phoneNumber}/sendcode")]
        public async Task<InvokeResult> SendCode(string phoneNumber)
        {
            Response.Headers.CacheControl = "no-store";
            var session = DeviceOwnerSession.Read(User);
            if (session == null || await session.LoadAsync(_repoManager, _deviceManager, _deviceOwnerRepo) == null)
                return InvokeResult.FromError("A current PIN-authenticated device session is required.");
            var phone = DeviceOwnerSmsChallenges.NormalizePhone(phoneNumber);
            if (!DeviceOwnerSmsChallenges.Shared.TryIssue(session, phone, out var token, out var code))
                return InvokeResult.FromError("Unable to send a verification code. Try again shortly.");
            try
            {
                var result = await _smsSender.SendAsync(phone, $"Please enter the following code {code} to verify your phone number");
                if (!result.Successful)
                {
                    DeviceOwnerSmsChallenges.Shared.Cancel(token);
                    return result;
                }
                Response.Cookies.Append(DeviceOwnerSmsChallenges.CookieName, token, new CookieOptions
                {
                    Secure = true, HttpOnly = true, SameSite = SameSiteMode.None, Path = "/", MaxAge = TimeSpan.FromMinutes(5)
                });
                return result;
            }
            catch
            {
                DeviceOwnerSmsChallenges.Shared.Cancel(token);
                throw;
            }
        }
    }

    // Device Owner Base has attribute for authenticated.
    public class OwnedDeviceController : DeviceOwnerBaseController
    {
        private readonly IDeviceRepositoryManager _repoManager;
        private readonly IDeviceManager _deviceManager;
        private readonly IDeviceOwnerManager _deviceOwnerManager;
        private readonly IRemoteConfigurationManager _remoteConfigurationManager;
        private readonly IDeviceOwnerRepo _deviceOwnerRepo;
        private readonly ISmsSender _smsSender;
        private readonly SignInManager<AppUser> _signInManager;
        private readonly IDeviceTypeRepo _deviceTypeRepo;
        private readonly IDeviceConfigHelper _deviceConfigHelper;




        public OwnedDeviceController(IDeviceRepositoryManager repoManager, ISmsSender smsSender, IDeviceOwnerRepo deviceOwnerRepo, IDeviceManager deviceManager, IDeviceOwnerManager deviceOwnerManager, IRemoteConfigurationManager remoteConfigurationManager, 
                                     IDeviceConfigHelper deviceConfigHelper, IAdminLogger adminLogger, IDeviceTypeRepo deviceTypeRepo, SignInManager<AppUser> signInManager) : base(adminLogger)
        {
            _repoManager = repoManager ?? throw new ArgumentNullException(nameof(repoManager));
            _deviceManager = deviceManager ?? throw new ArgumentNullException(nameof(deviceManager));
            _deviceOwnerManager = deviceOwnerManager ?? throw new ArgumentNullException(nameof(deviceOwnerManager));
            _remoteConfigurationManager = remoteConfigurationManager ?? throw new ArgumentNullException(nameof(remoteConfigurationManager));
            _deviceOwnerRepo = deviceOwnerRepo ?? throw new ArgumentNullException(nameof(deviceOwnerRepo));
            _signInManager = signInManager ?? throw new ArgumentNullException(nameof(signInManager));
            _smsSender = smsSender ?? throw new ArgumentNullException(nameof(smsSender));
            _deviceTypeRepo = deviceTypeRepo ?? throw new ArgumentNullException(nameof(deviceTypeRepo));
            _deviceConfigHelper = deviceConfigHelper ?? throw new ArgumentNullException(nameof(deviceConfigHelper));
        }

        private DeviceOwnerContext _authorizedSession;

        private async Task<DeviceOwnerContext> RequireSessionAsync()
        {
            if (_authorizedSession != null) return _authorizedSession;
            var session = DeviceOwnerSession.Read(User);
            if (session == null) throw new NotAuthorizedException("A current device-owner session is required.");
            _authorizedSession = await session.LoadAsync(_repoManager, _deviceManager, _deviceOwnerRepo);
            return _authorizedSession ?? throw new NotAuthorizedException("The device-owner session is no longer valid.");
        }

        public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            try { await RequireSessionAsync(); }
            catch (NotAuthorizedException)
            {
                context.Result = new JsonResult(InvokeResult.FromError("The device-owner session is not authorized.")) { StatusCode = 403 };
                return;
            }
            catch (UnauthorizedAccessException)
            {
                context.Result = new JsonResult(InvokeResult.FromError("The device-owner session is not authorized.")) { StatusCode = 403 };
                return;
            }
            await base.OnActionExecutionAsync(context, next);
        }

        private bool ConsumeCode(DeviceOwnerSession session, string phone, string code)
        {
            Response.Headers.CacheControl = "no-store";
            Request.Cookies.TryGetValue(DeviceOwnerSmsChallenges.CookieName, out var token);
            if (!DeviceOwnerSmsChallenges.Shared.TryConsume(token, session, phone, code)) return false;
            Response.Cookies.Delete(DeviceOwnerSmsChallenges.CookieName, new CookieOptions { Secure = true, HttpOnly = true, SameSite = SameSiteMode.None, Path = "/" });
            return true;
        }

        private async Task<InvokeResult<DeviceOwnerUser>> AssignAndSignInAsync(DeviceOwnerContext context, DeviceOwnerUser owner)
        {
            var org = OrgEntityHeader;
            var actor = UserEntityHeader;
            var assignment = await _deviceOwnerManager.AssignOwnerToDeviceAsync(context.Repository, context.Device.Id, owner.Id, true, org, actor);
            if (!assignment.Successful) return InvokeResult<DeviceOwnerUser>.FromInvokeResult(assignment);

            // Confirm both persisted sides before granting the new account session.
            var deviceResult = await _deviceManager.GetDeviceByIdAsync(context.Repository, context.Device.Id, org, actor);
            var storedOwner = await _deviceOwnerRepo.FindByIdAsync(owner.Id);
            if (deviceResult?.Successful != true ||
                !DeviceOwnerSession.MatchesDevice(context.Repository, deviceResult.Result, org.Id, context.Repository.Id.ToString(), context.Device.Id.ToString()) ||
                !DeviceOwnerSession.MatchesOwner(storedOwner, context.Repository, deviceResult.Result))
                return InvokeResult<DeviceOwnerUser>.FromError("Ownership assignment requires reconciliation.");

            var response = DeviceOwnerSession.Response(storedOwner, context.Repository, deviceResult.Result);
            var pages = await _deviceConfigHelper.GetHomePagesAsync(deviceResult.Result.DeviceConfiguration.Id, org, actor);
            response.HomePage = pages.CustomPage;
            response.MobileHomePage = pages.CustomMobilePage;
            await _signInManager.SignInAsync(DeviceOwnerSession.PrincipalUser(response), false);
            return InvokeResult<DeviceOwnerUser>.Create(response);
        }

        [HttpGet("/api/deviceowner/account/{phoneNumber}/{code}/login")]
        public async Task<InvokeResult<DeviceOwnerUser>> LoginExistingAccount(string phoneNumber, string code)
        {
            var context = await RequireSessionAsync();
            var phone = DeviceOwnerSmsChallenges.NormalizePhone(phoneNumber);
            if (!ConsumeCode(context.Session, phone, code))
                return InvokeResult<DeviceOwnerUser>.FromError("Invalid or expired verification code.");
            var ownerResult = await _deviceOwnerManager.GetOwnerByPhoneAsync(phone, OrgEntityHeader, UserEntityHeader);
            var owner = ownerResult?.Result;
            if (ownerResult?.Successful != true || owner == null || owner.IsAnonymous || owner.IsDeleted == true ||
                !DeviceOwnerSession.Same(owner.OwnerOrganization?.Id, context.Session.OrganizationId) ||
                DeviceOwnerSmsChallenges.NormalizePhone(owner.PhoneNumber) != phone)
                return InvokeResult<DeviceOwnerUser>.FromError("Device owner account is not available.");
            return await AssignAndSignInAsync(context, owner);
        }


        [HttpGet("/device/api/ownerreg/set")]
        public async Task<InvokeResult> SetOwnerRegistrationAsync([FromBody] DeviceOwnerUser ownerRegistration)
        {
            var repo = (await RequireSessionAsync()).Repository;
            return await _deviceManager.SetDeviceOwnerRegistrationAsync(repo, CurrentDevice.Id, ownerRegistration, OrgEntityHeader, UserEntityHeader);
        }

        [HttpPut("/device/api/device/sensor")]
        public async Task<InvokeResult> SetDeviceSensorThreshold([FromBody] SensorSettings settings)
        {
            var repo = (await RequireSessionAsync()).Repository;
            var result = await _deviceManager.GetDeviceByIdAsync(repo, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);
            if (result.Successful)
            {
                var device = result.Result;
                var sensor = device.SensorCollection.FirstOrDefault(sns => sns.PortIndex == settings.PortIndex && sns.Technology.Id == settings.Technology.Id);
                
                if(settings.HighThreshold.HasValue)
                    sensor.HighThreshold = settings.HighThreshold;
                
                if(settings.LowThreshold.HasValue)
                    sensor.LowThreshold = settings.LowThreshold;
               
                if (!String.IsNullOrEmpty(settings.Name))
                    sensor.Name = settings.Name;

                await _deviceManager.UpdateDeviceAsync(repo, device, OrgEntityHeader, UserEntityHeader);

                return result.ToInvokeResult();
            }
            else
            {
                return result.ToInvokeResult();
            }
        }

        [HttpPost("/api/device/current/contact")]
        public async Task<InvokeResult<ExternalContact[]>> AddDeviceNotificationUsers([FromBody] ExternalContact contact)
        {
            var sw = Stopwatch.StartNew();
            var repo = (await RequireSessionAsync()).Repository;
            var result = await _deviceManager.GetDeviceByIdAsync(repo, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);
            result.Timings.Insert(0, new ResultTiming() { Key = $"Load Repo {repo.Name}", Ms = sw.Elapsed.TotalMilliseconds });
            if (result.Successful)
            {
                var device = result.Result;
                device.LastUpdatedDate = UtcTimestamp.Now;
                device.NotificationContacts.Add(contact);
                await _deviceManager.UpdateDeviceAsync(repo, device, OrgEntityHeader, UserEntityHeader);
                return InvokeResult<ExternalContact[]>.Create(device.NotificationContacts.ToArray());
            }
            else
            {
                return InvokeResult<ExternalContact[]>.FromInvokeResult(result.ToInvokeResult());
            }
        }


        [HttpGet("/api/device/current/contact/factory")]
        public DetailResponse<ExternalContact> CreateExteranlContact()
        {
            return DetailResponse<ExternalContact>.Create();
        }

        [HttpPut("/api/device/current/contact")]
        public async Task<InvokeResult<ExternalContact[]>> UpdateDeviceNotificationUsers([FromBody] ExternalContact contact)
        {
            var sw = Stopwatch.StartNew();
            var repo = (await RequireSessionAsync()).Repository;
            var result = await _deviceManager.GetDeviceByIdAsync(repo, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);
            result.Timings.Insert(0, new ResultTiming() { Key = $"Load Repo {repo.Name}", Ms = sw.Elapsed.TotalMilliseconds });
            if (result.Successful)
            {
                var device = result.Result;
                device.LastUpdatedDate = UtcTimestamp.Now;
                var existing = device.NotificationContacts.FirstOrDefault(cnt => cnt.Id == contact.Id);
                if (existing == null)
                    return InvokeResult<ExternalContact[]>.FromError("Could not find contact to update");

                var idx = device.NotificationContacts.IndexOf(existing);
                device.NotificationContacts[idx] = contact;
                await _deviceManager.UpdateDeviceAsync(repo, device, OrgEntityHeader, UserEntityHeader);
                return InvokeResult<ExternalContact[]>.Create(device.NotificationContacts.ToArray());
            }
            else
            {
                return InvokeResult<ExternalContact[]>.FromInvokeResult(result.ToInvokeResult());
            }
        }

        [HttpDelete("/api/device/current/contact/{id}")]
        public async Task<InvokeResult<ExternalContact[]>> RemoveDeviceNotificationUsers(string id)
        {
            var sw = Stopwatch.StartNew();
            var repo = (await RequireSessionAsync()).Repository;
            var result = await _deviceManager.GetDeviceByIdAsync(repo, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);
            result.Timings.Insert(0, new ResultTiming() { Key = $"Load Repo {repo.Name}", Ms = sw.Elapsed.TotalMilliseconds });
            if (result.Successful)
            {
                var device = result.Result;
                device.LastUpdatedDate = UtcTimestamp.Now;
                var existing = device.NotificationContacts.FirstOrDefault(cnt => cnt.Id == id);
                if (existing == null)
                    return InvokeResult<ExternalContact[]>.FromError("Could not find contact to update");

                device.NotificationContacts.Remove(existing);
                await _deviceManager.UpdateDeviceAsync(repo, device, OrgEntityHeader, UserEntityHeader);
                return InvokeResult<ExternalContact[]>.Create(device.NotificationContacts.ToArray());
            }
            else
            {
                return InvokeResult<ExternalContact[]>.FromInvokeResult(result.ToInvokeResult());
            }
        }

        [HttpGet("/api/device/alarms/silence")]
        public async Task<InvokeResult> SilenceAlarmsAsync()
        {
            var repo = (await RequireSessionAsync()).Repository;
            return await _deviceManager.SilenceAlarmsAsync(repo, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);
        }


        [HttpGet("/api/device/error/{errorid}/silence")]
        public async Task<InvokeResult> SilenceErrorAsync(string errorid)
        {
            var repo = (await RequireSessionAsync()).Repository;
            return await _deviceManager.SilenceErrorAsync(repo, CurrentDevice.Id, errorid, OrgEntityHeader, UserEntityHeader);
        }


        [HttpGet("/api/device/error/{errorid}/clear")]
        public async Task<InvokeResult> ClearErrorAsync(string errorid)
        {
            var repo = (await RequireSessionAsync()).Repository;
            return await _deviceManager.ClearDeviceErrorAsync(repo, CurrentDevice.Id, errorid, OrgEntityHeader, UserEntityHeader);
        }

        [HttpGet("/api/device/reset/{newpin}")]
        public async Task<InvokeResult<Device>> SetNewPinAsync(string newpin)
        {
            var fullSw = Stopwatch.StartNew();
            var sw = Stopwatch.StartNew();
            var repo = (await RequireSessionAsync()).Repository;
            sw.Stop();
            var result = await _deviceManager.GetDeviceByIdAsync(repo, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);
            result.Timings.Insert(0, new ResultTiming() { Key = $"Load Repo {repo.Name}", Ms = sw.Elapsed.TotalMilliseconds });
            result.Timings.Add(new ResultTiming() { Key = $"Full device load {result.Result.Name}", Ms = fullSw.Elapsed.TotalMilliseconds });

            if (!result.Successful)
                return result;

            if (String.IsNullOrEmpty(newpin))
            {
                return InvokeResult<Device>.FromError($"Must provide a pin");
            }

            var regEx = new Regex(@"^[A-Za-z0-9]{4,8}$");
            if (!regEx.Match(newpin).Success)
            {
                return InvokeResult<Device>.FromError($"Must provide a pin that is between 4 and 9 characters and must include only letters and numbers.");
            }

            result.Result.DevicePin = newpin;
            result.Result.MustChangePin = false;
            result.Result.PinChangeDate = UtcTimestamp.Now;

            sw.Restart();
            await _deviceManager.UpdateDeviceAsync(repo, result.Result, OrgEntityHeader, UserEntityHeader);
            result.Timings.Add(new ResultTiming() { Key = $"Update device {result.Result.Name}", Ms = fullSw.Elapsed.TotalMilliseconds });
            return InvokeResult<Device>.Create(result.Result);
        }

        [HttpGet("/api/deviceowner/search/phone/{phoneNumber}")]
        public async Task<InvokeResult> LookupPhoneNumber(string phoneNumber)
        {
            await RequireSessionAsync();
            phoneNumber = phoneNumber.CleanPhoneNumber();
            var user = await _deviceOwnerManager.GetOwnerByPhoneAsync(phoneNumber, OrgEntityHeader, UserEntityHeader);
            return user.Successful ? InvokeResult.Success : user.ToInvokeResult();
        }

        [HttpGet("/api/deviceowner/account/{phoneNumber}/{code}/create")]
        public async Task<InvokeResult<DeviceOwnerUser>> CreateAccount(string phoneNumber, string code)
        {
            var context = await RequireSessionAsync();
            var phone = DeviceOwnerSmsChallenges.NormalizePhone(phoneNumber);
            if (!ConsumeCode(context.Session, phone, code))
                return InvokeResult<DeviceOwnerUser>.FromError("Invalid or expired verification code.");
            if (await _deviceOwnerRepo.FindByPhoneNumberAsync(phone) != null)
                return InvokeResult<DeviceOwnerUser>.FromError("An account already exists; use account sign-in.");

            var stamp = UtcTimestamp.Now;
            var owner = new DeviceOwnerUser
            {
                Key = phone, UserName = phone, PhoneNumber = phone, FirstName = String.Empty, LastName = String.Empty,
                Name = "TBD", IsAnonymous = false, OwnerOrganization = context.Repository.OwnerOrganization,
                CurrentDevice = context.Device.ToEntityHeader(), CurrentDeviceId = context.Device.DeviceId,
                CurrentRepo = context.Repository.ToEntityHeader(), CurrentDeviceConfig = context.Device.DeviceConfiguration,
                LastUpdatedDate = stamp, CreationDate = stamp
            };
            owner.CreatedBy = EntityHeader.Create(owner.Id, "REGISTRATION");
            owner.LastUpdatedBy = owner.CreatedBy;
            var create = await _deviceOwnerManager.CreateOwnerAsync(owner, OrgEntityHeader, UserEntityHeader);
            if (!create.Successful) return InvokeResult<DeviceOwnerUser>.FromInvokeResult(create);
            return await AssignAndSignInAsync(context, owner);
        }

        [HttpGet("/api/device/product/associate")]
        public async Task<InvokeResult> AssociateCurrentDevicWithUser(bool confirm)
        {
            var context = await RequireSessionAsync();
            if (context.Owner == null) return InvokeResult.FromError("Verify your phone number before assigning ownership.");
            return await _deviceOwnerManager.AssignOwnerToDeviceAsync(context.Repository, context.Device.Id,
                context.Owner.Id, confirm, OrgEntityHeader, UserEntityHeader);
        }

        [HttpPost("/api/device/owner")]
        public async Task<InvokeResult> SetOwnerInfo([FromBody] DeviceOwnerUserUpdateFields updates)
        {
            var context = await RequireSessionAsync();
            if (context.Owner == null || updates == null) return InvokeResult.FromError("A registered device owner is required.");
            var profile = new DeviceOwnerUser { Id = context.Owner.Id, FirstName = updates.FirstName,
                LastName = updates.LastName, EmailAddress = updates.Email };
            return await _deviceOwnerManager.UpdateOwnerAsync(profile, OrgEntityHeader, UserEntityHeader);
        }


        [HttpGet("/api/device/current")]
        public async Task<InvokeResult<Device>> GetCurrentDevice()
        {
            var repo = (await RequireSessionAsync()).Repository;
            return await _deviceManager.GetDeviceByIdAsync(repo, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);            
        }

        [HttpPut("/api/device/properties")]
        public async Task<InvokeResult<Device>> UpdatePropertiesWithPinAsync([FromBody] IEnumerable<AttributeValue> values)
        {
            var fullSw = Stopwatch.StartNew();
            var sw = Stopwatch.StartNew();
            var repo = (await RequireSessionAsync()).Repository;
            sw.Stop();
            var result = await _deviceManager.GetDeviceByIdAsync(repo, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);
            result.Timings.Insert(0, new ResultTiming() { Key = $"Load Repo {repo.Name}", Ms = sw.Elapsed.TotalMilliseconds });
            result.Timings.Add(new ResultTiming() { Key = $"Load Device {result.Result.Name}", Ms = fullSw.Elapsed.TotalMilliseconds });
            sw.Restart();
            foreach (var value in values)
            {
                var existing = result.Result.Properties.FirstOrDefault(prop => prop.Key == value.Key);
                if (existing == null)
                {
                    value.LastUpdated = UtcTimestamp.Now;
                    result.Result.Properties.Add(value);
                }
                else
                {
                    existing.LastUpdated = UtcTimestamp.Now;
                    existing.Value = value.Value;
                }
            }

            await _deviceManager.UpdateDeviceAsync(repo, result.Result, OrgEntityHeader, UserEntityHeader);
            result.Timings.Add(new ResultTiming() { Key = $"Update device {result.Result.Name}", Ms = fullSw.Elapsed.TotalMilliseconds });

            await _remoteConfigurationManager.SendAllPropertiesAsync(CurrentDeviceRepo.Id, CurrentDevice.Id, OrgEntityHeader, UserEntityHeader);

            return result;
        }
    }

    public class DeviceOwnerUserUpdateFields
    {
        public string FirstName { get; set; }
        public string LastName { get; set; }
        public string Email { get; set; }
    }

    public class SensorSettings
    {
        public int PortIndex { get; set; }
        public EntityHeader Technology { get; set; }
        public double? HighThreshold { get; set; }
        public double? LowThreshold { get; set; }
        public string Name { get; set; }
    }

    public static class PhoneExtensions
    {
        public static string CleanPhoneNumber(this string phoneNumber)
        {
            if (String.IsNullOrEmpty(phoneNumber))
                return String.Empty;

            return phoneNumber.Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "");
        }
    }


}
