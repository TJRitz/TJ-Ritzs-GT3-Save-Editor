using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using TJGT3SaveEditor.Core;

namespace TJGT3SaveEditor.App;

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
    public event EventHandler? CanExecuteChanged;
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class CarRow : ViewModelBase
{
    public required int Index { get; init; }
    public required CarRecord Record { get; init; }
    public required string Name { get; init; }
    public required string Label { get; init; }
    public bool Hidden { get; init; }
    public bool Known { get; init; }

    public int Slot => Index + 1;
    public string ColorHex => $"0x{Record.Color:X16}";
    public string TypeHex => $"0x{Record.Type:X16}";
    public string CodeHex => $"0x{Record.Code:X16}";
    public int PowerModifier => Record.PowerModifier;
    public int TravelMeter => Record.TravelMeter;
    public string HiddenMark => Hidden ? "Hidden" : "";
}

public sealed class LicenseTestRow : ViewModelBase
{
    private readonly Gt3SaveDocument _document;
    private readonly Action _onChanged;

    public LicenseTestRow(Gt3SaveDocument document, int testIndex, Action onChanged)
    {
        _document = document;
        TestIndex = testIndex;
        _onChanged = onChanged;
    }

    public int TestIndex { get; }
    public string LicenseName => Gt3Layout.LicenseNames[TestIndex / Gt3Layout.TestsPerLicense];
    public string TestName => $"{LicenseName}-{TestIndex % Gt3Layout.TestsPerLicense + 1}";

    public string Medal
    {
        get => _document.GetMedal(TestIndex).ToString();
        set
        {
            if (Enum.TryParse<LicenseMedal>(value, out var medal) && _document.GetMedal(TestIndex) != medal)
            {
                _document.SetMedal(TestIndex, medal);
                Raise(nameof(Medal));
                _onChanged();
            }
        }
    }

    public void Refresh() => Raise(nameof(Medal));
}

public sealed class LicenseGroup : ViewModelBase
{
    public required string Name { get; init; }
    public ObservableCollection<LicenseTestRow> Tests { get; } = new();
}

public sealed class MainViewModel : ViewModelBase
{
    private readonly CarCatalog _catalog;
    private readonly CarTemplates _templates;
    private SaveLocation? _location;
    private Gt3SaveDocument? _document;
    private CarRow? _selectedCar;
    private string _searchText = "";
    private string _statusText = "Open a PCSX2 memory card to get started.";
    private string _creditsText = "";
    private bool _includeHidden = true;

    public MainViewModel()
    {
        _catalog = CarCatalog.LoadEmbedded();
        _templates = CarTemplates.LoadEmbedded();
        CatalogSummary = $"{_catalog.Cars.Count} cars in catalog · {_templates.Count} stock templates";
    }

    public string CatalogSummary { get; }

    public ObservableCollection<CarRow> Cars { get; } = new();
    public ObservableCollection<LicenseGroup> LicenseGroups { get; } = new();

    public bool HasSave => _document is not null;
    public bool IsDirty => _document?.IsDirty ?? false;
    public Gt3SaveDocument? Document => _document;
    public SaveLocation? Location => _location;

    public string SaveTitle => _location is null ? "No save open" : _location.DisplayName;
    public string RegionText => _document is null ? "" : Gt3RegionInfo.DisplayName(_document.Region);
    public string CrcText => _document is null ? "" : _document.CrcValid ? "Checksum OK" : "Checksum mismatch — saving will rewrite it";
    public string CarCountText => _document is null ? "" : $"{_document.CarCount} / {Gt3Layout.MaxCars} cars";
    public string RegionWarning => _document is { RegionMismatch: true }
        ? "Folder region and save language disagree — car operations use the folder region."
        : "";

    public int Days => _document?.Days ?? 0;
    public int Races => _document?.Races ?? 0;
    public int Wins => _document?.Wins ?? 0;
    public int Trophies => _document?.Trophies ?? 0;
    public int BonusCars => _document?.BonusCars ?? 0;
    public string MedalSummary
    {
        get
        {
            if (_document is null) return "";
            var (gold, silver, bronze, none) = _document.MedalCounts();
            return $"Gold {gold} · Silver {silver} · Bronze {bronze} · None {none}";
        }
    }

    public CarRow? SelectedCar
    {
        get => _selectedCar;
        set { if (Set(ref _selectedCar, value)) Raise(nameof(SelectedCarDetails)); }
    }

    public string SelectedCarDetails
    {
        get
        {
            if (_selectedCar is null) return "Select a car to see its details.";
            var r = _selectedCar.Record;
            var lines = new List<string>
            {
                _selectedCar.Name,
                $"Label: {_selectedCar.Label}",
                $"Code: 0x{r.Code:X16}",
                $"Color: 0x{r.Color:X16}",
                $"Type: 0x{r.Type:X16}",
                $"Power Modifier: {r.PowerModifier}",
                $"Travel Meter: {r.TravelMeter}",
                "",
                "Parts:"
            };
            for (int i = 0; i < Gt3Layout.CarPartCount; i++)
                lines.Add($"  {Gt3Layout.PartNames[i]}: 0x{r.GetPart(i):X16}");
            return string.Join("\n", lines);
        }
    }

    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) RefreshCars(keepSelection: false); }
    }

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    public string CreditsText
    {
        get => _creditsText;
        set => Set(ref _creditsText, value);
    }

    public bool IncludeHidden
    {
        get => _includeHidden;
        set => Set(ref _includeHidden, value);
    }

    public void Load(SaveLocation location)
    {
        var bytes = location.ReadGameData();
        _document = Gt3SaveDocument.Parse(bytes, location.RegionHint);
        _location = location;
        _creditsText = _document.Credits.ToString("N0");
        RefreshAll();
        StatusText = _document.CrcValid
            ? $"Opened {location.DisplayName} — {_document.CarCount} cars, checksum OK."
            : $"Opened {location.DisplayName} — {_document.CarCount} cars. Warning: checksum mismatch (file may be corrupt); saving will rewrite the checksum.";
        if (location is Ps2CardLocation cardLocation)
            StatusText += $" Card free space: {cardLocation.FreeBytes / 1024.0:N0} KB.";
    }

    public void RefreshAll()
    {
        RefreshCars(keepSelection: true);
        RefreshLicenses();
        Raise(nameof(HasSave));
        Raise(nameof(IsDirty));
        Raise(nameof(SaveTitle));
        Raise(nameof(RegionText));
        Raise(nameof(CrcText));
        Raise(nameof(CarCountText));
        Raise(nameof(RegionWarning));
        Raise(nameof(Days));
        Raise(nameof(Races));
        Raise(nameof(Wins));
        Raise(nameof(Trophies));
        Raise(nameof(BonusCars));
        Raise(nameof(MedalSummary));
        Raise(nameof(CreditsText));
    }

    private void RefreshCars(bool keepSelection)
    {
        int? selectedIndex = keepSelection ? _selectedCar?.Index : null;
        Cars.Clear();
        if (_document is null) { _selectedCar = null; Raise(nameof(SelectedCar)); return; }
        for (int i = 0; i < _document.Cars.Count; i++)
        {
            var record = _document.Cars[i];
            var catalogCar = _catalog.Find(record.Code);
            var row = new CarRow
            {
                Index = i,
                Record = record,
                Name = catalogCar?.Name ?? $"Unknown car (0x{record.Code:X16})",
                Label = catalogCar?.Label ?? "—",
                Hidden = catalogCar?.Hidden ?? false,
                Known = catalogCar is not null
            };
            if (!string.IsNullOrWhiteSpace(_searchText) &&
                !row.Name.Contains(_searchText, StringComparison.OrdinalIgnoreCase) &&
                !row.Label.Contains(_searchText, StringComparison.OrdinalIgnoreCase))
                continue;
            Cars.Add(row);
        }
        _selectedCar = selectedIndex is int idx ? Cars.FirstOrDefault(c => c.Index == idx) : Cars.FirstOrDefault();
        Raise(nameof(SelectedCar));
        Raise(nameof(SelectedCarDetails));
    }

    private void RefreshLicenses()
    {
        LicenseGroups.Clear();
        if (_document is null) return;
        for (int lic = 0; lic < Gt3Layout.LicenseCount; lic++)
        {
            var group = new LicenseGroup { Name = $"{Gt3Layout.LicenseNames[lic]} License" };
            for (int t = 0; t < Gt3Layout.TestsPerLicense; t++)
                group.Tests.Add(new LicenseTestRow(_document, lic * Gt3Layout.TestsPerLicense + t, OnDocumentChanged));
            LicenseGroups.Add(group);
        }
    }

    private void OnDocumentChanged()
    {
        Raise(nameof(IsDirty));
        Raise(nameof(MedalSummary));
    }

    public AddAllPreview PreviewAddAll()
    {
        if (_document is null) throw new InvalidOperationException("No save is open.");
        return _document.PreviewAddAll(_catalog, _templates, _includeHidden);
    }

    public AddAllResult ApplyAddAll()
    {
        if (_document is null) throw new InvalidOperationException("No save is open.");
        var result = _document.AddAllCars(_catalog, _templates, _includeHidden);
        RefreshAll();
        return result;
    }

    public void DeleteSelected()
    {
        if (_document is null || _selectedCar is null) return;
        _document.DeleteCar(_selectedCar.Index);
        RefreshAll();
    }

    public void DuplicateSelected()
    {
        if (_document is null || _selectedCar is null) return;
        _document.DuplicateCar(_selectedCar.Index);
        RefreshAll();
    }

    public byte[] ExportSelected() =>
        _document is not null && _selectedCar is not null
            ? _document.ExportCar(_selectedCar.Index)
            : throw new InvalidOperationException("Select a car first.");

    public void ImportCar(byte[] recordBytes)
    {
        if (_document is null) throw new InvalidOperationException("No save is open.");
        _document.ImportCar(recordBytes);
        RefreshAll();
    }

    public void SetCreditsFromText()
    {
        if (_document is null) return;
        var cleaned = _creditsText.Replace(",", "").Replace(" ", "").Trim();
        if (!long.TryParse(cleaned, out long credits) || credits < 0)
            throw new Gt3FormatException("Credits must be a whole number, 0 or more.");
        _document.SetCredits(credits);
        _creditsText = credits.ToString("N0");
        RefreshAll();
    }

    public void MaxCredits()
    {
        if (_document is null) return;
        _document.MaxCredits();
        _creditsText = _document.Credits.ToString("N0");
        RefreshAll();
    }

    public void GoldAllLicenses()
    {
        if (_document is null) return;
        _document.GoldAllLicenses();
        RefreshAll();
    }

    public string Save()
    {
        if (_document is null || _location is null) throw new InvalidOperationException("No save is open.");
        _document.VerifySerialized();
        var bytes = _document.Serialize();
        _location.WriteGameData(bytes);
        string backup = _location.LastBackupPath ?? "(no backup path reported)";
        // Reload so the dirty flag resets against the written bytes.
        _document = Gt3SaveDocument.Parse(bytes, _location.RegionHint);
        RefreshAll();
        return backup;
    }
}
