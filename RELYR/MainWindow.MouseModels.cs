using System.Windows;
using MenuItem = System.Windows.Controls.MenuItem;

namespace RELYR;

public partial class MainWindow
{
    void ChooseMouseModel_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        menu.Items.Add(new MenuItem { Header = LocalizationService.Text("機種別の割り当ては標準プロファイルで使用します"), IsEnabled = false });
        var profile = CurrentProfile;
        var models = MouseModels.Connected().Concat(config.MouseModelProfiles.Keys).Distinct().Order();
        foreach (string model in models)
        {
            config.MouseModelProfiles.TryGetValue(model, out string? owner);
            bool assigned = owner == profile.Id;
            string label = model == engine.ActiveMouseModel ? model + " (" + LocalizationService.Text("操作中") + ")" : model;
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = assigned };
            item.Click += (_, _) =>
            {
                if (assigned) config.MouseModelProfiles.Remove(model);
                else config.MouseModelProfiles[model] = profile.Id;
                MarkDirty();
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 1)
            menu.Items.Add(new MenuItem { Header = LocalizationService.Text("接続中のマウスがありません"), IsEnabled = false });
        menu.Items.Add(new System.Windows.Controls.Separator());
        var detect = new MenuItem { Header = LocalizationService.Text("追加ボタンを検出") };
        detect.Click += Detect_Click;
        menu.Items.Add(detect);
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
    }

    Profile? MouseProfile() => ResolveMouseProfile(appliedConfig, AppliedProfile, engine.MouseExecutionModel);

    internal static Profile? ResolveMouseProfile(AppConfig state, Profile active, string? model)
    {
        // Application-specific profiles own their complete set of assignments.
        // A device profile applies from the standard profile only.
        if (state.Profiles.Count == 0 || active != state.Profiles[0] || model == null
            || !state.MouseModelProfiles.TryGetValue(model, out var id))
            return null;
        return state.Profiles.FirstOrDefault(profile => profile.Id == id);
    }
}
