using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CodexWidget;

public sealed class ViewModel : INotifyPropertyChanged
{
    private string _mainLine = "– tokens · –";
    private string _status = "updating…";
    private string? _error;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Caption => "Codex today";
    public string MainLine { get => _mainLine; set => Set(ref _mainLine, value); }
    /// <summary>Subtle indicator: "updating…", "⚠ error", empty otherwise.</summary>
    public string Status { get => _status; set => Set(ref _status, value); }
    public string? Error { get => _error; set => Set(ref _error, value); }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
