using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorldDevTests;
using Stats;
using Stats.Filters;
using Stats.Widgets_Legacy;
using UnityEngine;
using Verse;

namespace StatsForked.DevTests;

// Expected behaviour (player report 2026-11-26, CHANGELOG): the Source filter's options popup on Weapons / Melee is wide and
// tall enough for every option's text in the Small font it draws with, each column fits the 60%-of-screen height it is split
// at, and the whole popup lies on screen, so every option can be clicked. The popup used to be measured with whatever font
// the caller had active; this case opens it with the Tiny font active to guard that.
// Mechanical setup: the Melee Weapons table is opened from the Open-table menu and drawn; the Source filter's popup window is
// constructed by reflection, as the filter button does, and added to the window stack. Nothing is clicked. The default set
// has one source, so a second case feeds the same popup 60 installed mods' names to split it into several columns.
public class FilterPopupBatch : Batch
{
    private const int Frames = 15;
    private const string ManyId = "stats.filter-popup-columns";
    // GUIStyles.Global.Pad / PadXs and the popup's hover shift, which are internal to Core.
    private const float PadHor = 10f, PadVer = 3f, HoverShift = 4f;
    private static readonly FieldInfo Tables = AccessTools.Field(typeof(Stats.MainTabWindow), "_tables");
    private static readonly FieldInfo Menu = AccessTools.Field(typeof(Stats.MainTabWindow), "_tableDefsMenu");
    private static readonly FieldInfo MenuOptions = AccessTools.Field(typeof(FloatMenu), "options");

    public override string Id => "stats-filter-popup";
    public override int SegmentCount => 1;
    public override int MapSize => 75;
    public override TimeSpan WallLimit => TimeSpan.FromMinutes(5);
    public override IReadOnlyList<PlannedCase> Plan { get; } = new[] { new PlannedCase("stats.source-filter-popup", Levels.Mechanical), new PlannedCase(ManyId, Levels.Mechanical) };

    private static MainButtonDef Button => DefDatabase<MainButtonDef>.GetNamedSilentFail("StatsTab");

    // The first HorizontalContainer below a widget, through its extension wrappers: the popup's row of columns.
    private static HorizontalContainer Columns(Widget widget)
    {
        for (var w = widget; w != null; w = (w as Stats.Widgets_Legacy.Extensions.WidgetExtension)?.Widget)
            if (w is HorizontalContainer h) return h;
        return null;
    }

    private static List<Widget> Children(Widget container) => (List<Widget>)AccessTools.Field(container.GetType(), "Children").GetValue(container);

    public override IEnumerable<Wait> Segment(int index, BatchContext ctx)
    {
        const string id = "stats.source-filter-popup";
        var settings = StatsMod.Instance.Settings;
        settings.openTableDefNames.Clear();
        settings.openTableNames.Clear();
        settings.activeTableIndex = -1;
        ctx.Setup("Developer cleared the Stats table session in the runner's isolated mod settings");

        Find.MainTabsRoot.SetCurrentTab(Button, false);
        yield return Wait.Frames(30);
        var window = Find.WindowStack.WindowOfType<Stats.MainTabWindow>();
        var options = window == null ? new List<FloatMenuOption>() : (List<FloatMenuOption>)MenuOptions.GetValue(Menu.GetValue(window));
        var meleeDef = DefDatabase<TableDef>.GetNamedSilentFail("MeleeWeapons");
        var option = meleeDef == null ? null : options.FirstOrDefault(o => o.Label == meleeDef.LabelCap.ToString());
        if (!Kit.Require(ctx, id, (window != null, "the Stats tab opened"), (option != null, "the Open-table menu lists Weapons / Melee")))
        {
            Kit.SkipRemaining(ctx, this, "the Melee Weapons table could not be opened", CoverageReasons.SetupFailed);
            yield break;
        }
        option.action();
        yield return Wait.Frames(Frames);

        var record = ((IList)Tables.GetValue(window)).Cast<object>().Last();
        var table = AccessTools.Field(record.GetType(), "TableWidget").GetValue(record);
        OTMFilter<ModContentPack> filter = null;
        foreach (var entry in (IEnumerable)AccessTools.Field(table.GetType(), "_filters").GetValue(table))
        {
            var w = AccessTools.Property(entry.GetType(), "Widget")?.GetValue(entry) ?? AccessTools.Field(entry.GetType(), "Widget")?.GetValue(entry);
            if (w is OTMFilter<ModContentPack> f) { filter = f; break; }
        }
        if (!Kit.Require(ctx, id, (filter != null, "the Melee Weapons table has a Source filter")))
        {
            Kit.SkipRemaining(ctx, this, "the table has no Source filter", CoverageReasons.SetupFailed);
            yield break;
        }

        var baseType = typeof(NTMFilter<ModContentPack, ModContentPack>);
        var optionList = (List<NTMFilterOption<ModContentPack>>)AccessTools.Property(baseType, "OptionsList").GetValue(filter);
        var operators = AccessTools.Field(baseType, "Operators").GetValue(filter);
        var popupType = baseType.GetNestedType("OptionsWindowWidget", BindingFlags.NonPublic).MakeGenericType(typeof(ModContentPack), typeof(ModContentPack));

        foreach (var w in OpenAndMeasure(ctx, id, popupType, optionList, filter, operators, $"the Source filter's popup ({optionList.Count} sources)", false)) yield return w;

        // Many sources: the same popup fed 60 installed mods' names, enough for several columns on any screen.
        var many = ModLister.AllInstalledMods.Select(m => m.Name).Where(n => !string.IsNullOrEmpty(n)).Distinct().OrderBy(n => n).Take(60)
            .Select(n => new NTMFilterOption<ModContentPack>(null, n)).ToList();
        foreach (var w in OpenAndMeasure(ctx, ManyId, popupType, many, filter, operators, $"the popup with {many.Count} installed mods' names as its options", true)) yield return w;

        Find.MainTabsRoot.EscapeCurrentTab(false);
        yield return Wait.Frames(5);
    }

    private static IEnumerable<Wait> OpenAndMeasure(BatchContext ctx, string id, Type popupType, List<NTMFilterOption<ModContentPack>> optionList,
        object filter, object operators, string what, bool expectColumns)
    {
        // Open it with a different font active, as a caller drawing in Tiny would.
        var origFont = Text.Font;
        Text.Font = GameFont.Tiny;
        Window popup;
        try { popup = (Window)Activator.CreateInstance(popupType, optionList, filter, operators); }
        finally { Text.Font = origFont; }
        Find.WindowStack.Add(popup);
        ctx.Setup($"Developer opened {what} with the Tiny font active");
        yield return Wait.Frames(3);

        var listSize = (Vector2)AccessTools.Field(popupType, "OptionsListSize").GetValue(popup);
        var toolbarSize = (Vector2)AccessTools.Field(popupType, "ToolbarSize").GetValue(popup);
        bool scrolls = (bool)AccessTools.Field(popupType, "WillScrollHor").GetValue(popup);
        var rect = popup.windowRect;
        bool stillOpen = Find.WindowStack.IsOpen(popup);
        var columns = Columns((Widget)AccessTools.Field(popupType, "OptionsList").GetValue(popup));
        var columnRows = columns == null ? new List<int>() : Children(columns).Select(col => Children(Unwrap(col)).Count).ToList();

        // What each column needs in the Small font the labels draw with.
        Text.Font = GameFont.Small;
        float needWidth = 0f, needHeight = 0f, maxHeight = UI.screenHeight * 0.6f - toolbarSize.y;
        int next = 0, column = 0;
        var tooTall = new List<int>();
        foreach (int rows in columnRows)
        {
            var labels = optionList.Skip(next).Take(rows).ToList();
            next += rows;
            needWidth += labels.Max(o => Text.CalcSize(o.Label).x) + PadHor * 2f + HoverShift;
            float height = labels.Sum(o => Text.CalcSize(o.Label).y + PadVer * 2f) + (rows - 1);
            needHeight = Mathf.Max(needHeight, height);
            if (height > maxHeight + 0.5f) tooTall.Add(column);
            column++;
        }
        Text.Font = origFont;

        float shownListHeight = rect.height - toolbarSize.y - 2f - (scrolls ? GenUI.ScrollBarWidth + 1f : 0f);
        bool onScreen = rect.x >= 0f && rect.y >= 0f && rect.xMax <= UI.screenWidth + 0.5f && rect.yMax <= UI.screenHeight + 0.5f;
        var c = ctx.Begin(id).Expect("optionsInColumns", optionList.Count).Expect("listWidth", $">= {needWidth:F0}").Expect("listHeight", $">= {needHeight:F0}")
            .Observe("sources", optionList.Count).Observe("columns", columnRows.Count).Observe("rowsPerColumn", string.Join(",", columnRows))
            .Observe("listSize", $"{listSize.x:F0}x{listSize.y:F0}").Observe("window", $"{rect.x:F0},{rect.y:F0} {rect.width:F0}x{rect.height:F0}")
            .Observe("screen", $"{UI.screenWidth}x{UI.screenHeight}").Observe("scrollsHorizontally", scrolls).Observe("stillOpen", stillOpen);
        c.Step(columnRows.Sum() == optionList.Count, "every source is in a column");
        c.Step(listSize.x + 0.5f >= needWidth, "the list is wide enough for each column's longest source name");
        c.Step(listSize.y + 0.5f >= needHeight, "the list is tall enough for each column's rows");
        c.Step(tooTall.Count == 0, $"every column fits the popup's height limit of {maxHeight:F0}px");
        c.Step(shownListHeight + 0.5f >= listSize.y, "the window shows the whole list's height");
        c.Step(onScreen, "the window lies on screen");
        if (expectColumns) c.Step(columnRows.Count > 1, "the options are split into several columns");
        c.Conclude();

        if (stillOpen) popup.Close(false);
    }

    private static Widget Unwrap(Widget w)
    {
        while (w is Stats.Widgets_Legacy.Extensions.WidgetExtension e) w = e.Widget;
        return w;
    }
}
