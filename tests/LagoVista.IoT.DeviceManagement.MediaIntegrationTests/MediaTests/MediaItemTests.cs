// --- BEGIN CODE INDEX META (do not edit) ---
// ContentHash: b9ade6f821a7d2f475de04710215abeb44447cc00302ff819d0d66838275f91d
// IndexVersion: 2
// --- END CODE INDEX META ---
using LagoVista.Core.Models;
using LagoVista.IoT.DeviceManagement.Core;
using LagoVista.IoT.DeviceManagement.Core.Models;
using LagoVista.IoT.DeviceManagement.Repos.Repos;
using LagoVista.IoT.Logging.Loggers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using System.Threading.Tasks;

namespace LagoVista.IoT.DeviceManagement.MediaIntegrationTests.MediaTests
{
    [TestClass]
    public class MediaItemTests
    {
        /* 
 * NOte if this fails run again, it will delete the test contianer after initial run, and sometimes we get a delete conflict, should never happen in production,
 * this is really an integration test, not sure how much time should be put in to fixing. */

        private static DeviceRepository GetTestDeviceRepo()
        {
            if (System.String.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable("AZUREACCOUNTID")) ||
                System.String.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable("AZUREACCESSKEY")))
                Assert.Inconclusive("Media integration requires AZUREACCOUNTID and AZUREACCESSKEY.");

            var deviceRepo = new DeviceRepository()
            {
                DeviceArchiveStorageSettings = new ConnectionSettings()
                {
                    AccountId = System.Environment.GetEnvironmentVariable("AZUREACCOUNTID"),
                    AccessKey = System.Environment.GetEnvironmentVariable("AZUREACCESSKEY"),
                },
                Key = "defaultrepo",
                Id = "784128C7CC214A4CA80957C2334A00C1"
            };

            return deviceRepo;
        }

        [TestMethod]
        public async Task GetMediaItems()
        {
            var mock = new Mock<IDeviceArchiveReportUtils>();
            var itemRepo = new DeviceMediaItemRepo(new AdminLogger(new Utils.LogWriter()));
            var items = await itemRepo.GetMediaItemsForDeviceAsync(GetTestDeviceRepo(), "A79528C7CC214A4CA80957C2334A0033", new LagoVista.Core.Models.UIMetaData.ListRequest() { });
            Assert.IsTrue(items.Successful);
        }
    }
}
