using System.Net;
using System.Web;
using HimbeertoniRaidTool.Common.Extensions;
using HimbeertoniRaidTool.Plugin.Connectors.Utils;
using HimbeertoniRaidTool.Plugin.DataManagement;
using HimbeertoniRaidTool.Plugin.Localization;
using HimbeertoniRaidTool.Plugin.UI;
using Newtonsoft.Json;
using Serilog;

namespace HimbeertoniRaidTool.Plugin.Connectors;

internal class XivGearAppConnector : WebConnector, IReadOnlyGearConnector
{
    private readonly HrtDataManager _hrtDataManager;
    private readonly TaskManager _taskManager;
    public XivGearAppConnector(HrtDataManager hrtDataManager, TaskManager taskManager, ILogger logger,
                               ConfigurationManager configurationManager) : base(
        logger, new RateLimit(5, TimeSpan.FromSeconds(10)))
    {
        _hrtDataManager = hrtDataManager;
        _taskManager = taskManager;

        _taskManager.RegisterTask(
            new HrtTask<HrtUiMessage>(
                () => UpdateAllSets(configurationManager.CoreConfig.Data.UpdateXivGearBisOnStartup,
                                    configurationManager.CoreConfig.Data.XivGearUpdateIntervalDays),
                logger.Write, $"Update {GearSetManager.XivGear.FriendlyName()} sets"));
    }
    private const string WEB_BASE_URL = "https://xivgear.app/?page=sl|";
    private const string GEAR_WEB_BASE_URL = WEB_BASE_URL + "?page=sl|";
    private const string API_BASE_URL = "https://api.xivgear.app/";
    private const string GEAR_API_BASE_URL = API_BASE_URL + "shortlink/";

    private static JsonSerializerSettings _jsonSettings => new()
    {
        StringEscapeHandling = StringEscapeHandling.Default,
        FloatParseHandling = FloatParseHandling.Double,
        FloatFormatHandling = FloatFormatHandling.DefaultValue,
        DateParseHandling = DateParseHandling.DateTime,
        DateTimeZoneHandling = DateTimeZoneHandling.Utc,
        DateFormatHandling = DateFormatHandling.IsoDateFormat,
        NullValueHandling = NullValueHandling.Ignore,
        MissingMemberHandling = MissingMemberHandling.Ignore,
        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
    };


    public bool BelongsToThisService(string url)
    {
        url = HttpUtility.UrlDecode(url);
        return url.StartsWith(WEB_BASE_URL) || url.StartsWith(API_BASE_URL);
    }
    public string GetId(string url) => HttpUtility.UrlDecode(url).Split('|')[^1];
    public string GetWebUrl(string id) => $"{GEAR_WEB_BASE_URL}{id}";
    public IList<ExternalBiSDefinition> GetBiSList(Job job) => [];
    private static bool IsSheetInternal(string content) =>
        JsonConvert.DeserializeObject<XivGearSheet>(content)?.sets?.Count > 0;

    public IList<ExternalBiSDefinition> GetPossibilities(string id)
    {
        Logger.Debug("Getting possibilities for {Id}", id);
        var httpResponse = MakeWebRequest(GEAR_API_BASE_URL + id);
        if (httpResponse is null || !httpResponse.IsSuccessStatusCode) return [];
        var readTask = httpResponse.Content.ReadAsStringAsync();
        readTask.Wait();
        var sheet = JsonConvert.DeserializeObject<XivGearSheet>(readTask.Result);
        if (sheet?.sets == null)
        {
            var set = JsonConvert.DeserializeObject<XivGearSheet>(readTask.Result);
            return set is null ? [] : [new ExternalBiSDefinition(GearSetManager.XivGear, id, 0, set.name ?? "")];
        }
        int idx = 0;
        return sheet.sets.Select(set => new ExternalBiSDefinition(GearSetManager.XivGear, id, idx++, set.name ?? ""))
                    .ToList();
    }

    public void RequestGearSetUpdate(GearSet set, Action<HrtUiMessage>? messageCallback = null,
                                     string taskName = "Gearset Update")
    {
        messageCallback ??= _ => { };
        _taskManager.RegisterTask(new HrtTask<HrtUiMessage>(() => UpdateGearSet(set), messageCallback, taskName));
    }
    public HrtUiMessage UpdateGearSet(GearSet set)
    {
        HrtUiMessage failureMessage = new(string.Format(GeneralLoc.XivGearAppConnector_GetGearSet_Error, set.Name),
                                          HrtUiMessageType.Failure);
        if (set.ExternalId.Equals(""))
            return failureMessage;
        failureMessage = new HrtUiMessage($"{failureMessage.Message} ({set.ExternalId})", HrtUiMessageType.Failure);
        var httpResponse = MakeWebRequest(GEAR_API_BASE_URL + set.ExternalId);
        if (httpResponse == null)
            return failureMessage;
        if (httpResponse.StatusCode == HttpStatusCode.NotFound)
        {
            set.ManagedBy = GearSetManager.Hrt;
            set.ExternalId = string.Empty;
            return new HrtUiMessage($"Set {set.Name} is not available at {WEB_BASE_URL}. It is now managed locally",
                                    HrtUiMessageType.Warning);

        }
        var readTask = httpResponse.Content.ReadAsStringAsync();
        readTask.Wait();
        XivGearSet? xivSet;
        if (IsSheetInternal(readTask.Result))
        {
            var xivGearSheet = JsonConvert.DeserializeObject<XivGearSheet>(readTask.Result, _jsonSettings);
            xivSet = xivGearSheet?.sets?[set.ExternalIdx];
            if (xivSet != null && xivGearSheet != null)
            {
                xivSet.timestamp = xivGearSheet.timestamp;
            }
        }
        else
        {
            xivSet = JsonConvert.DeserializeObject<XivGearSet>(readTask.Result, _jsonSettings);
        }
        if (xivSet == null)
            return failureMessage;
        set.Name = xivSet.name ?? "";
        set.TimeStamp = DateTime.UnixEpoch.AddMilliseconds(xivSet.timestamp);
        set.LastExternalFetchDate = DateTime.UtcNow;
        set.Food = new FoodItem(xivSet.food);
        HrtUiMessage successMessage = new(string.Format(GeneralLoc.XivGearAppConnector_GetGearSet_Success, set.Name),
                                          HrtUiMessageType.Success);
        FillItem(xivSet.items["Weapon"], GearSetSlot.MainHand);
        FillItem(xivSet.items["Head"], GearSetSlot.Head);
        FillItem(xivSet.items["Body"], GearSetSlot.Body);
        FillItem(xivSet.items["Hand"], GearSetSlot.Hands);
        FillItem(xivSet.items["Legs"], GearSetSlot.Legs);
        FillItem(xivSet.items["Feet"], GearSetSlot.Feet);
        FillItem(xivSet.items["Ears"], GearSetSlot.Ear);
        FillItem(xivSet.items["Neck"], GearSetSlot.Neck);
        FillItem(xivSet.items["Wrist"], GearSetSlot.Wrist);
        FillItem(xivSet.items["RingRight"], GearSetSlot.Ring1);
        FillItem(xivSet.items["RingLeft"], GearSetSlot.Ring2);
        //FillItem(xivSet.offHand, GearSetSlot.OffHand);
        return successMessage;

        void FillItem(XivItem item, GearSetSlot slot)
        {
            if (item.id < 0) return;
            set[slot] = new GearItem((uint)item.id)
            {
                IsHq = new Item((uint)item.id).CanBeHq,
            };
            foreach (var materia in item.materia)
            {
                if (materia.id < 0) continue;
                set[slot].AddMateria(new MateriaItem((uint)materia.id));
            }
        }
    }

    public HrtUiMessage UpdateAllSets(bool updateAll, int maxAgeInDays)
    {
        var oldestValid = DateTime.UtcNow - new TimeSpan(maxAgeInDays, 0, 0, 0);
        int totalCount = 0;
        int updateCount = 0;
        foreach (var gearSet in _hrtDataManager.GetTable<GearSet>().GetValues()
                                               .Where(set => set.ManagedBy == GearSetManager.XivGear))
        {
            totalCount++;
            if (!gearSet.IsEmpty && (gearSet.LastExternalFetchDate >= oldestValid || !updateAll)) continue;
            var message = UpdateGearSet(gearSet);
            switch (message.MessageType)
            {
                case HrtUiMessageType.Error or HrtUiMessageType.Failure:
                    Logger.Error("{Message}", message.Message);
                    break;
                case HrtUiMessageType.Warning:
                    Logger.Warning("{Message}", message.Message);
                    break;
            }
            updateCount++;
        }

        return new HrtUiMessage(
            string.Format(GeneralLoc.Connector_UpdateAllSets_Finished, updateCount, totalCount, "XivGear"));

    }

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
#pragma warning disable CS0649 // Field is never assigned to, and will always have its default value
    // ReSharper disable InconsistentNaming
    // ReSharper disable CollectionNeverUpdated.Local
    // ReSharper disable ClassNeverInstantiated.Local
    private class XivGearSheet
    {
        public string? name;
        public List<XivGearSet>? sets;
        public string job;
        public string description;
        public ulong timestamp;
    }

    private class XivGearSet
    {
        public string? name;
        public string job;
        public Dictionary<string, XivItem> items;
        public uint food;
        public ulong timestamp;
    }

    private class XivItem
    {
        public int id;
        public List<XivItem> materia;
    }
    // ReSharper restore ClassNeverInstantiated.Local
    // ReSharper restore InconsistentNaming
    // ReSharper restore CollectionNeverUpdated.Local
#pragma warning restore CS0649 // Field is never assigned to, and will always have its default value
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
}