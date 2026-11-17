using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using HimbeertoniRaidTool.Common.Extensions;
using HimbeertoniRaidTool.Common.Localization;
using HimbeertoniRaidTool.Plugin.Localization;
using HimbeertoniRaidTool.Plugin.UI;

namespace HimbeertoniRaidTool.Plugin.Modules.Planner.Ui;

internal class CalendarUi : HrtWindow
{
    private readonly PlannerModule _module;
    private int _year;
    private int _inputYear;
    private bool _inputHasChanged;
    private DateTime _inputLastChanged;
    private readonly Queue<HrtUiMessage> _messageQueue = new();
    private (HrtUiMessage message, DateTime time)? _currentMessage;
    private Month _month;

    public DayOfWeek FirstDayOfWeek => _module.Configuration.Data.FirstDayOfWeek;

    public CalendarUi(PlannerModule module) : base(module.Services.UiSystem, "##calendarUi")
    {
        _module = module;
        Title = PlannerLoc.CalendarUi_Title;
        _year = DateTime.Today.Year;
        _inputYear = DateTime.Today.Year;
        _month = (Month)DateTime.Today.Month;
        _inputLastChanged = DateTime.Now;
        (Size, SizeCondition) = (ImGui.GetIO().DisplaySize / 3, ImGuiCond.FirstUseEver);
        Persistent = true;
        IsOpen = false;
    }
    internal void HandleMessage(HrtUiMessage message) => _messageQueue.Enqueue(message);
    private HrtUiMessage? GetCurrentUiMessage()
    {
        if (_currentMessage.HasValue
         && _currentMessage.Value.time + _currentMessage.Value.message.MessageTime < DateTime.Now)
            _currentMessage = null;
        while (!_currentMessage.HasValue && _messageQueue.TryDequeue(out var message))
        {
            _currentMessage = message.MessageType != HrtUiMessageType.Discard ? (message, DateTime.Now) : null;
        }
        return _currentMessage?.message;
    }

    public override void Draw()
    {
        DrawHeader();
        ProcessInput();
        ImGui.NewLine();
        DrawCalendar();
    }

    private void ProcessInput()
    {
        if (!_inputHasChanged)
            return;
        if (!IsValidYear(_inputYear) && _inputLastChanged + TimeSpan.FromSeconds(1) > DateTime.Now) return;
        _year = ToValidYear(_inputYear);
        _inputYear = _year;
        _inputHasChanged = false;
        return;

        static bool IsValidYear(int year)
        {
            return year is >= 1970 and <= 3000;
        }
        static int ToValidYear(int year)
        {
            return Math.Clamp(year, 1970, 3000);
        }
    }

    private void DrawHeader()
    {
        _module.Services.ModuleManager.DrawGlobalButtons();
        var message = GetCurrentUiMessage();
        if (message is not null)
        {
            ImGui.SameLine();
            ImGui.TextColored(message.Value.Color, message.Value.Message);
        }
        if (ImGuiHelper.Button(FontAwesomeIcon.AngleLeft, "prevMonth", "Show last month"))
        {
            if (_month == Month.January)
            {
                _inputYear--;
                _month = Month.December;
                _inputHasChanged = true;
            }
            else
            {
                _month--;
            }
        }
        ImGui.SameLine();
        if (ImGuiHelper.Button(FontAwesomeIcon.AngleRight, "nextMonth", "Show next month"))
        {
            if (_month == Month.December)
            {
                _inputYear++;
                _month = Month.January;
                _inputHasChanged = true;
            }
            else
            {
                _month++;
            }
        }
        ImGui.SameLine();

        //Right
        ImGui.SetNextItemWidth(ScaleFactor * 200);
        InputHelper.Combo(CommonLoc.Month, ref _month);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ScaleFactor * 200);
        if (ImGui.InputInt(CommonLoc.Year, ref _inputYear))
        {
            _inputLastChanged = DateTime.Now;
            _inputHasChanged = true;
        }
        ImGui.SameLine();
        if (ImGuiHelper.Button(PlannerLoc.ui_btn_today, PlannerLoc.ui_btn_tt_today))
        {
            var now = DateTime.Now;
            _inputYear = _year = now.Year;
            _month = (Month)now.Month;
        }
        ImGui.Text(GeneralLoc.CalendarUi_txt_Active_session);
        ImGui.SameLine();
        if (_module.ActiveSession is null)
            ImGui.Text(GeneralLoc.CommonTerms_None);
        else
        {
            ImGui.TextColored(Colors.TextPetrol, $"{_module.ActiveSession}");
            ImGuiHelper.AddTooltip(GeneralLoc.CalendarUi_tt_Click_to_edit);
            if (ImGui.IsItemClicked())
                _module.Services.UiSystem.EditWindows.Create(_module.ActiveSession);
        }
    }

    private void DrawCalendar() => ImGuiHelper.DrawMonth("calendar", new DateOnly(_year, (int)_month, 1), DrawDay);

    private void DrawDay(DateOnly date, bool isThisMonth)
    {
        var entries = _module.GetRaidSessions(date.ToDateTime(TimeOnly.MinValue));
        using var disabled = ImRaii.Disabled(!isThisMonth);
        using var color =
            ImRaii.PushColor(ImGuiCol.Text, Colors.TextPetrol, date == DateOnly.FromDateTime(DateTime.Today));
        ImGui.Spacing();
        ImGui.Text($"{date.Day}");
        ImGui.SameLine();
        if (ImGuiHelper.AddButton<RaidSession>($"#add{date.DayOfYear}"))
            _module.Services.UiSystem.EditWindows.Create(new RaidSession(date.ToDateTime(TimeOnly.MinValue)));
        bool hasDrawn = false;

        foreach (var calendarEntry in entries)
        {
            using var table = ImRaii.Table("##calendarEntry", 2,
                                           ImGuiTableFlags.BordersOuter | ImGuiTableFlags.SizingStretchProp);
            ImGui.TableNextColumn();
            hasDrawn = true;
            int maxInstances = GameInfo.CurrentSavageTier?.Bosses.Count ?? 0;
            //Potentially read from entry
            ImGui.Text($"{calendarEntry.StartTime:t} - {calendarEntry.Name}");
            ImGui.Text($"{calendarEntry.Participants.Count(e => e.InvitationStatus.WillBePresent())}"
                     + $"/{calendarEntry.Participants.Count()} Players");
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                foreach (var participant in calendarEntry.Participants)
                {
                    using var statusColor = ImRaii.PushColor(ImGuiCol.Text, participant.InvitationStatus.Color());
                    ImGui.Text($"{participant.Character}: {participant.InvitationStatus}");
                }
                ImGui.EndTooltip();
            }
            ImGui.Text($"{calendarEntry.PlannedContent.Count}/{maxInstances} Instances");
            if (ImGui.IsItemHovered() && calendarEntry.PlannedContent.Any())
            {
                ImGui.BeginTooltip();
                foreach (var content in calendarEntry.PlannedContent)
                {
                    using var statusColor =
                        ImRaii.PushColor(ImGuiCol.Text, content.Killed ? Colors.TextGreen : Colors.TextWhite);
                    ImGui.Text($"{content.Instance}: {content.Plan}");
                }
                ImGui.EndTooltip();
            }
            ImGui.TableNextColumn();
            if (ImGuiHelper.EditButton(calendarEntry, calendarEntry.LocalId.ToString()))
                _module.Services.UiSystem.EditWindows.Create(calendarEntry, null, null, DeleteEntry);
            if (ImGuiHelper.Button(FontAwesomeIcon.Copy, "Copy", "Copy session"))
                UiSystem.AddWindow(new CopySessionWindow(UiSystem, calendarEntry));
            continue;

            void DeleteEntry()
            {
                _module.Services.HrtDataManager.GetTable<RaidSession>().TryRemove(calendarEntry);
            }
        }
        if (!hasDrawn) ImGui.Text(PlannerLoc.UI_Calendar_Day_Nothing);
        ImGui.Spacing();
        ImGui.Spacing();
    }
}