using System.Collections.ObjectModel;
using RepoForge.Services;

namespace RepoForge.ViewModels;

public class RunHistoryViewModel : ViewModelBase
{
    public ObservableCollection<RunHistoryEntry> Entries { get; } = [];

    public void Load()
    {
        Entries.Clear();
        var service = new RunHistoryService();
        foreach (var entry in service.Load())
            Entries.Add(entry);
    }
}
