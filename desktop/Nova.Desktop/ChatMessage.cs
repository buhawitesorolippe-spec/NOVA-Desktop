using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nova.Desktop;

public sealed class ChatMessage(string role, string content, bool canRetry = false) : INotifyPropertyChanged
{
    public string Role { get; } = role;
    public bool CanRetry { get; private set; } = canRetry;
    private string? _storedMessageId;
    public bool HasStoredMessage => !string.IsNullOrWhiteSpace(_storedMessageId);
    public bool CanEdit => IsUser && HasStoredMessage;
    public bool CanRegenerate => !IsUser && HasStoredMessage && !CanRetry;
    public bool CanDelete => CanRegenerate;
    private string _content = content;
    private string? _generationMetricsText;
    public string Content
    {
        get => _content;
        set
        {
            if (_content == value)
                return;
            _content = value;
            OnPropertyChanged();
        }
    }
    public string? GenerationMetricsText
    {
        get => _generationMetricsText;
        private set
        {
            if (_generationMetricsText == value)
                return;
            _generationMetricsText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasGenerationMetrics));
        }
    }
    public bool HasGenerationMetrics => !string.IsNullOrWhiteSpace(GenerationMetricsText);
    public bool IsUser => Role == "user";
    public string Speaker => IsUser ? "DU" : "NOVA";

    internal void SetGenerationMetrics(GenerationMetrics? metrics) =>
        GenerationMetricsText = metrics?.DisplayText;

    internal void SetGenerationMetricsText(string? text) =>
        GenerationMetricsText = text;

    public void LinkStoredMessage(string id)
    {
        if (_storedMessageId == id)
            return;
        _storedMessageId = id;
        OnPropertyChanged(nameof(HasStoredMessage));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanRegenerate));
        OnPropertyChanged(nameof(CanDelete));
    }

    public string? StoredMessageId => _storedMessageId;

    public void DisableRetry()
    {
        if (!CanRetry)
            return;
        CanRetry = false;
        OnPropertyChanged(nameof(CanRetry));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
