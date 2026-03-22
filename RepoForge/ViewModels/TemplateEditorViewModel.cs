using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Microsoft.Win32;
using RepoForge.Models;
using RepoForge.Services;

namespace RepoForge.ViewModels;

public class TemplateEditorViewModel : INotifyPropertyChanged
{
    private readonly string _repoRoot;
    private string _filePath;
    private string _matchPattern;
    private string _replaceWith;
    private int _previewMajor = 1;
    private int _previewMinor = 2;
    private int _previewPatch = 3;

    public event Action<bool>? RequestClose;

    public string RepoName => Path.GetFileName(
        _repoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    public string FilePath
    {
        get => _filePath;
        set
        {
            _filePath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FileExists));
            OnPropertyChanged(nameof(PreviewResult));
        }
    }

    public string MatchPattern
    {
        get => _matchPattern;
        set
        {
            _matchPattern = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PatternError));
            OnPropertyChanged(nameof(HasPatternError));
            OnPropertyChanged(nameof(PreviewResult));
        }
    }

    public string ReplaceWith
    {
        get => _replaceWith;
        set
        {
            _replaceWith = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PreviewResult));
        }
    }

    public int PreviewMajor
    {
        get => _previewMajor;
        set { _previewMajor = value; OnPropertyChanged(); OnPropertyChanged(nameof(PreviewResult)); }
    }

    public int PreviewMinor
    {
        get => _previewMinor;
        set { _previewMinor = value; OnPropertyChanged(); OnPropertyChanged(nameof(PreviewResult)); }
    }

    public int PreviewPatch
    {
        get => _previewPatch;
        set { _previewPatch = value; OnPropertyChanged(); OnPropertyChanged(nameof(PreviewResult)); }
    }

    public bool FileExists => File.Exists(
        Path.Combine(_repoRoot, _filePath.Replace('/', Path.DirectorySeparatorChar)));

    public string? PatternError
    {
        get
        {
            try { _ = new Regex(_matchPattern); return null; }
            catch (Exception ex) { return ex.Message; }
        }
    }

    public bool HasPatternError => PatternError != null;

    public string PreviewResult
    {
        get
        {
            if (HasPatternError) return "(invalid pattern)";
            try
            {
                return _replaceWith
                    .Replace("{MAJOR}", _previewMajor.ToString())
                    .Replace("{MINOR}", _previewMinor.ToString())
                    .Replace("{PATCH}", _previewPatch.ToString());
            }
            catch
            {
                return "(error)";
            }
        }
    }

    public ICommand BrowseFileCommand { get; }
    public ICommand ResetToDefaultCommand { get; }
    public ICommand AddFieldCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }

    public ObservableCollection<TemplateFieldViewModel> ExtraFields { get; } = [];

    public TemplateEditorViewModel(string repoRoot, TemplateProfile profile)
    {
        _repoRoot = repoRoot;
        _filePath = profile.FilePath;
        _matchPattern = profile.MatchPattern;
        _replaceWith = profile.ReplaceWith;

        BrowseFileCommand = new RelayCommand(BrowseFile);
        ResetToDefaultCommand = new RelayCommand(ResetToDefault);
        AddFieldCommand = new RelayCommand(AddField);
        SaveCommand = new RelayCommand(Save, () => !HasPatternError && ExtraFields.All(f => !f.HasPatternError));
        CancelCommand = new RelayCommand(() => RequestClose?.Invoke(false));

        foreach (var f in profile.ExtraFields)
            ExtraFields.Add(TemplateFieldViewModel.FromModel(f, RemoveField));
    }

    private void AddField()
    {
        ExtraFields.Add(new TemplateFieldViewModel(RemoveField));
    }

    private void RemoveField(TemplateFieldViewModel vm)
    {
        ExtraFields.Remove(vm);
    }

    private void BrowseFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select version template file",
            InitialDirectory = _repoRoot,
            Filter = "All files (*.*)|*.*|Jinja2 templates (*.j2)|*.j2|Header files (*.h)|*.h"
        };
        if (dlg.ShowDialog() != true) return;

        var full = dlg.FileName;
        var root = _repoRoot.TrimEnd('\\', '/');
        FilePath = full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? full[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/')
            : full;
    }

    private void ResetToDefault()
    {
        var def = new TemplateProfile();
        FilePath = def.FilePath;
        MatchPattern = def.MatchPattern;
        ReplaceWith = def.ReplaceWith;
        ExtraFields.Clear();
    }

    private void Save()
    {
        TemplateProfileService.Save(_repoRoot, new TemplateProfile
        {
            FilePath = _filePath,
            MatchPattern = _matchPattern,
            ReplaceWith = _replaceWith,
            ExtraFields = [.. ExtraFields.Select(f => f.ToModel())]
        });
        RequestClose?.Invoke(true);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Editable row in the extra-fields DataGrid of <see cref="TemplateEditorViewModel"/>.</summary>
public class TemplateFieldViewModel : INotifyPropertyChanged
{
    private string _name;
    private string _matchPattern;
    private string _replaceWith;
    private string _value;

    public TemplateFieldViewModel(Action<TemplateFieldViewModel> remove,
        string name = "field",
        string matchPattern = @"\{\{\s*field\s*\}\}",
        string replaceWith = @"{{ ""{VALUE}"" }}",
        string value = "")
    {
        _name = name;
        _matchPattern = matchPattern;
        _replaceWith = replaceWith;
        _value = value;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }
    }

    public string MatchPattern
    {
        get => _matchPattern;
        set
        {
            _matchPattern = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PatternError));
            OnPropertyChanged(nameof(HasPatternError));
        }
    }

    public string ReplaceWith
    {
        get => _replaceWith;
        set { _replaceWith = value; OnPropertyChanged(); OnPropertyChanged(nameof(PreviewResult)); }
    }

    public string Value
    {
        get => _value;
        set { _value = value; OnPropertyChanged(); OnPropertyChanged(nameof(PreviewResult)); }
    }

    public string? PatternError
    {
        get
        {
            try { _ = new Regex(_matchPattern); return null; }
            catch (Exception ex) { return ex.Message; }
        }
    }

    public bool HasPatternError => PatternError != null;

    public string PreviewResult
    {
        get
        {
            try { return _replaceWith.Replace("{VALUE}", _value); }
            catch { return "(error)"; }
        }
    }

    public ICommand RemoveCommand { get; }

    public TemplateField ToModel() => new()
    {
        Name = _name,
        MatchPattern = _matchPattern,
        ReplaceWith = _replaceWith,
        Value = _value
    };

    public static TemplateFieldViewModel FromModel(TemplateField f, Action<TemplateFieldViewModel> remove)
        => new(remove, f.Name, f.MatchPattern, f.ReplaceWith, f.Value);

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
