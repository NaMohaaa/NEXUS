using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nexus.App.ViewModels;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class CollectionSync
{
    /// <summary>Turns <paramref name="current"/> into <paramref name="target"/> with the fewest moves, so scroll position, selection and animations survive.</summary>
    public static void SyncTo<T>(this ObservableCollection<T> current, IReadOnlyList<T> target) where T : class
    {
        var wanted = new HashSet<T>(target, ReferenceEqualityComparer.Instance);
        for (var i = current.Count - 1; i >= 0; i--)
            if (!wanted.Contains(current[i])) current.RemoveAt(i);

        for (var i = 0; i < target.Count; i++)
        {
            if (i < current.Count && ReferenceEquals(current[i], target[i])) continue;
            var from = -1;
            for (var j = i + 1; j < current.Count; j++)
                if (ReferenceEquals(current[j], target[i])) { from = j; break; }
            if (from >= 0) current.Move(from, i);
            else current.Insert(i, target[i]);
        }
    }
}
