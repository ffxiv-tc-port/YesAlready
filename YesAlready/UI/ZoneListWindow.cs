using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons.ImGuiMethods;
using ECommons.LanguageHelpers;
using Dalamud.Bindings.ImGui;
using System.Linq;
using System.Numerics;

namespace YesAlready.Interface;

internal class ZoneListWindow : Window
{
    public static string Title = $"{Name} " + "Zone List".Loc();
    private bool sortZoneByName = false;
    public ZoneListWindow() : base(Title)
    {
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreDraw()
    {
        base.PreDraw();
        // Window 套用 Size 時會再乘 GlobalScale，這裡先除掉，只留字級比。
        Size = new Vector2(525, 600).Scale() / ImGuiHelpers.GlobalScale;
    }

    public override void Draw()
    {
        using var _ = ImRaii.PushColor(ImGuiCol.ResizeGrip, 0);

        ImGui.Text("Current ID: ??".Loc(Svc.ClientState.TerritoryType));

        ImGui.Checkbox("Sort by Name".Loc(), ref sortZoneByName);

        ImGui.Columns(2);

        ImGui.Text("ID");
        ImGui.NextColumn();

        ImGui.Text("Name".Loc());
        ImGui.NextColumn();

        ImGui.Separator();

        var names = P.TerritoryNames.AsEnumerable();

        if (sortZoneByName)
            names = names.ToList().OrderBy(kvp => kvp.Value);

        foreach (var kvp in names)
        {
            ImGui.Text($"{kvp.Key}");
            ImGui.NextColumn();

            ImGui.Text($"{kvp.Value}");
            ImGui.NextColumn();
        }

        ImGui.Columns(1);
    }
}
