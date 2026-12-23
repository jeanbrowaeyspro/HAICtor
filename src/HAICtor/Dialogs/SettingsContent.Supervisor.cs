using System.Globalization;
using System.Windows.Controls;
using HAICtor.Core.Localization;
using HAICtor.Core.Sessions;
using HAICtor.Core.Supervision;

namespace HAICtor.Dialogs;

/// <summary>Rubrique "Superviseur vocal" : activation, niveaux, modèle et fermeture après un silence.</summary>
public sealed partial class SettingsContent
{
    internal static readonly IReadOnlyList<SessionChoice<SupervisorActionLevel>> SupervisorActions =
    [
        new(SupervisorActionLevel.Inform, "Inform: answers and prepares"),
        new(SupervisorActionLevel.Transmit, "Transmit: sends and opens sessions"),
        new(SupervisorActionLevel.Pilot, "Pilot: also answers permissions"),
    ];

    internal static readonly IReadOnlyList<SessionChoice<SupervisorInterruptLevel>> SupervisorInterrupts =
    [
        new(SupervisorInterruptLevel.OnRequest, "On request only"),
        new(SupervisorInterruptLevel.Important, "Important: waits, blockages, conflicts"),
        new(SupervisorInterruptLevel.All, "Everything, turn ends included"),
    ];

    public CheckBox? SupervisorBox { get; private set; }

    public ComboBox SupervisorActionBox { get; private set; } = null!;

    public ComboBox SupervisorInterruptBox { get; private set; } = null!;

    public ComboBox SupervisorModelBox { get; private set; } = null!;

    public TextBox SupervisorIdleBox { get; private set; } = null!;

    private Grid SupervisorSection()
    {
        SupervisorBox = Check("Turn on the voice supervisor", _settings.SupervisorEnabled);
        SupervisorBox.Checked += (_, _) => DownloadMissing();
        SupervisorActionBox = ChoiceBox(SupervisorActions, _settings.SupervisorAction);
        SupervisorInterruptBox = ChoiceBox(SupervisorInterrupts, _settings.SupervisorInterrupt);
        List<SessionChoice<string>> models =
        [
            new("", "Smallest ChatGPT model"),
            .. ModelCatalog.Models.Where(model => model.Group == ModelCatalog.CodexGroup).Select(model => new SessionChoice<string>(model.Value, model.Label)),
        ];
        // Modèle choisi quand la liste de Codex n'est pas encore lue : gardé.
        if (models.All(model => model.Value != _settings.SupervisorModel))
            models.Add(new(_settings.SupervisorModel, _settings.SupervisorModel));
        SupervisorModelBox = ChoiceBox(models, _settings.SupervisorModel);
        SupervisorIdleBox = ShortBox(Math.Max(0, _settings.SupervisorIdleMinutes).ToString(CultureInfo.InvariantCulture));
        var idle = new StackPanel { Orientation = Orientation.Horizontal };
        idle.Children.Add(SupervisorIdleBox);
        idle.Children.Add(new TextBlock
        {
            Text = Localizer.Instance["min (0 = never)"],
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Margin = new System.Windows.Thickness(8, 0, 0, 0),
        });
        var grid = SectionGrid("Voice supervisor",
            "One voice conversation about all sessions, with your ChatGPT subscription only. The keyword opens it. Announcements then follow the level chosen here.");
        AddRow(grid, SupervisorBox);
        AddRow(grid, SupervisorActionBox, "What it can do");
        AddRow(grid, SupervisorInterruptBox, "When it speaks by itself");
        AddRow(grid, SupervisorModelBox, "Supervisor model");
        AddRow(grid, idle, "Close after silence");
        return grid;
    }

    private void ApplySupervisor()
    {
        _settings.SupervisorEnabled = SupervisorBox?.IsChecked == true;
        _settings.SupervisorAction = Selected<SupervisorActionLevel>(SupervisorActionBox);
        _settings.SupervisorInterrupt = Selected<SupervisorInterruptLevel>(SupervisorInterruptBox);
        _settings.SupervisorModel = Selected<string>(SupervisorModelBox);
        if (int.TryParse(SupervisorIdleBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
            _settings.SupervisorIdleMinutes = Math.Min(minutes, 60);
    }
}
