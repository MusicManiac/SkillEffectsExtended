using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;

namespace SkillEffectsExtended;

/// <summary>
/// Sends F12 claim-time settings to the server, which saves them for the current profile.
/// </summary>
internal sealed class MailClaimSettingsSync
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Serializes updates and reads current values after acquiring the gate so older requests cannot win.
    /// </summary>
    internal async Task SynchronizeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var settings = new
            {
                questRewardClaimTimePercentPerLevel = Plugin.QuestRewardClaimTimePercentPerLevel.Value,
                insuranceClaimTimePercentPerLevel = Plugin.InsuranceClaimTimePercentPerLevel.Value
            };
            string response = await RequestHandler.PostJsonAsync(
                "/skill-effects-extended/mail-claim-settings", JsonConvert.SerializeObject(settings));
            if (JObject.Parse(response).Value<bool>("success") != true)
            {
                throw new InvalidOperationException("The server did not accept the mail claim settings.");
            }

            Plugin.MailClaimServerAvailable = true;
        }
        finally
        {
            _gate.Release();
        }
    }
}
