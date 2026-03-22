using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RepoForge.ViewModels;

/// <summary>
/// Base class for all ViewModels.
/// Provides <see cref="INotifyPropertyChanged"/> and the <see cref="SetField{T}"/> helper
/// that raises <see cref="PropertyChanged"/> only when the value actually changes.
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>
    /// Assigns <paramref name="value"/> to <paramref name="field"/> and raises
    /// <see cref="PropertyChanged"/> if the value changed.
    /// Returns <c>true</c> when the assignment was made.
    /// </summary>
    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
