using System.Collections.ObjectModel;
using RepoForge.Services;

namespace RepoForge.ViewModels;

public class RunHistoryViewModel : ViewModelBase
{
    private readonly RunHistoryService _service;

    public RunHistoryViewModel() : this(new RunHistoryService()) { }

    public RunHistoryViewModel(RunHistoryService service) => _service = service;

    public ObservableCollection<RunHistoryEntry> Entries { get; } = [];

    public void Load()
    {
        Entries.Clear();
        foreach (var entry in _service.Load())
            Entries.Add(entry);
    }
}
