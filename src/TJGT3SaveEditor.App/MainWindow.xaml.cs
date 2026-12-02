using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TJGT3SaveEditor.Core;

namespace TJGT3SaveEditor.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        Closing += MainWindow_Closing;
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_vm.IsDirty && !ConfirmDiscard())
            e.Cancel = true;
    }

    private bool ConfirmDiscard()
    {
        var result = MessageBox.Show(
            "You have unsaved changes. Discard them?",
            "Unsaved changes", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        return result == MessageBoxResult.Yes;
    }

    private bool GuardDirty() => !_vm.IsDirty || ConfirmDiscard();

    private void ShowError(Exception ex) =>
        MessageBox.Show(ex.Message, "GT3 Save Editor", MessageBoxButton.OK, MessageBoxImage.Error);

    private void OpenPath(string path)
    {
        try
        {
            var locations = SaveLoader.FindLocations(path);
            SaveLocation location = locations.Count == 1
                ? locations[0]
                : PickLocation(locations) ?? throw new OperationCanceledException();
            _vm.Load(location);
        }
        catch (OperationCanceledException)
        {
            // User cancelled the picker.
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private SaveLocation? PickLocation(IReadOnlyList<SaveLocation> locations)
    {
        var list = new ListBox { Margin = new Thickness(12) };
        foreach (var loc in locations)
            list.Items.Add(new ListBoxItem { Content = loc.DisplayName, Tag = loc });
        list.SelectedIndex = 0;

        var ok = new Button { Content = "Open", Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(12, 0, 6, 12) };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 12, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(list);

        var dialog = new Window
        {
            Title = "Choose a GT3 save",
            Width = 460,
            Height = 320,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        cancel.Click += (_, _) => dialog.DialogResult = false;
        list.MouseDoubleClick += (_, _) => dialog.DialogResult = true;

        return dialog.ShowDialog() == true && list.SelectedItem is ListBoxItem { Tag: SaveLocation chosen } ? chosen : null;
    }

    private void OpenCard_Click(object sender, RoutedEventArgs e)
    {
        if (!GuardDirty()) return;
        var dialog = new OpenFileDialog
        {
            Title = "Open PCSX2 memory card",
            Filter = "PCSX2 memory cards (*.ps2;*.mcd)|*.ps2;*.mcd|All files (*.*)|*.*"
        };
        string memcards = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PCSX2", "memcards");
        if (Directory.Exists(memcards)) dialog.InitialDirectory = memcards;
        if (dialog.ShowDialog() == true) OpenPath(dialog.FileName);
    }

    private void FindCard_Click(object sender, RoutedEventArgs e)
    {
        if (!GuardDirty()) return;
        try
        {
            var candidates = Pcsx2CardFinder.FindCards();
            if (candidates.Count == 0)
            {
                MessageBox.Show(
                    "No PCSX2 memory cards were found in the usual places (Documents\\PCSX2\\memcards and PCSX2 install folders).\n\n" +
                    "Boot GT3 in PCSX2 once and create a save — PCSX2 will make Mcd001.ps2 in Documents\\PCSX2\\memcards. Then try again, or use Open PCSX2 Card to browse to it yourself.",
                    "Find My PCSX2 Card", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var list = new ListBox { Margin = new Thickness(12) };
            foreach (var c in candidates)
            {
                string label = $"{Path.GetFileName(c.Path)} — {c.Note}{(c.HasGt3Save ? " · GT3 save found" : "")} · {c.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
                list.Items.Add(new ListBoxItem { Content = label, Tag = c });
            }
            list.SelectedIndex = 0;

            var ok = new Button { Content = "Open", Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(12, 0, 6, 12) };
            var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 12, 12) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            panel.Children.Add(buttons);
            panel.Children.Add(list);

            var dialog = new Window
            {
                Title = "Find My PCSX2 Card",
                Width = 560,
                Height = 340,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = panel
            };
            ok.Click += (_, _) => dialog.DialogResult = true;
            cancel.Click += (_, _) => dialog.DialogResult = false;
            list.MouseDoubleClick += (_, _) => dialog.DialogResult = true;

            if (dialog.ShowDialog() == true && list.SelectedItem is ListBoxItem { Tag: Pcsx2CardCandidate candidate })
                OpenPath(candidate.Path);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (!GuardDirty()) return;
        var dialog = new OpenFileDialog
        {
            Title = "Open GT3 save file",
            Filter = "GT3 saves (*.psu;*.ps2;*.mcd)|*.psu;*.ps2;*.mcd|Raw game data (GAMEDATA)|*GAMEDATA*|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true) OpenPath(dialog.FileName);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!GuardDirty()) return;
        var dialog = new OpenFolderDialog { Title = "Open a GT3 save folder or PCSX2 folder card" };
        if (dialog.ShowDialog() == true) OpenPath(dialog.FolderName);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string backup = _vm.Save();
            _vm.StatusText = $"Saved. Backup written to {backup}";
            MessageBox.Show($"Saved.\n\nBackup: {backup}", "GT3 Save Editor", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void AddAll_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var preview = _vm.PreviewAddAll();
            string message =
                $"Add {preview.WillAdd.Count} cars to your garage?\n\n" +
                $"Already owned: {preview.AlreadyOwned.Count}\n" +
                (preview.MissingTemplate.Count > 0 ? $"No stock template available: {preview.MissingTemplate.Count}\n" : "") +
                (preview.SkippedForCap.Count > 0 ? $"Skipped (garage would pass 200): {preview.SkippedForCap.Count}\n" : "") +
                "\nAdded cars are stock. Nothing is written until you press Save.";
            var result = MessageBox.Show(message, "Add All Cars", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            var added = _vm.ApplyAddAll();
            _vm.StatusText = $"Added {added.Added.Count} cars. Press Save to write them to your card.";
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        try { _vm.DuplicateSelected(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedCar is null) return;
        string message = $"Delete {_vm.SelectedCar.Name} from the garage?";
        if (_vm.SelectedCar.Index == 0)
            message += "\n\nThis is car #1 in the garage. GT3 appears to keep your currently selected car in slot 1, so deleting it will change which car is selected when you load the save.";
        var result = MessageBox.Show(message,
            "Delete car", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;
        try { _vm.DeleteSelected(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ExportCar_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var bytes = _vm.ExportSelected();
            var dialog = new SaveFileDialog
            {
                Title = "Export car",
                Filter = "GT3 car (*.gt3car)|*.gt3car|All files (*.*)|*.*",
                FileName = $"{_vm.SelectedCar?.Label ?? "car"}.gt3car"
            };
            if (dialog.ShowDialog() == true)
            {
                File.WriteAllBytes(dialog.FileName, bytes);
                _vm.StatusText = $"Exported {_vm.SelectedCar?.Name} to {dialog.FileName}";
            }
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void ImportCar_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import car",
                Filter = "GT3 car (*.gt3car)|*.gt3car|All files (*.*)|*.*"
            };
            if (dialog.ShowDialog() != true) return;
            var bytes = File.ReadAllBytes(dialog.FileName);
            _vm.ImportCar(bytes);
            _vm.StatusText = $"Imported a car from {Path.GetFileName(dialog.FileName)}. Press Save to write it.";
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void SetCredits_Click(object sender, RoutedEventArgs e)
    {
        try { _vm.SetCreditsFromText(); _vm.StatusText = "Credits set. Press Save to write them."; }
        catch (Exception ex) { ShowError(ex); }
    }

    private void MaxCredits_Click(object sender, RoutedEventArgs e)
    {
        try { _vm.MaxCredits(); _vm.StatusText = "Credits maxed at 99,999,999. Press Save to write them."; }
        catch (Exception ex) { ShowError(ex); }
    }

    private void GoldLicenses_Click(object sender, RoutedEventArgs e)
    {
        try { _vm.GoldAllLicenses(); _vm.StatusText = "All 48 license tests set to Gold. Press Save to write them."; }
        catch (Exception ex) { ShowError(ex); }
    }
}
