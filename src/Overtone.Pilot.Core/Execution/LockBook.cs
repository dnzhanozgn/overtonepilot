namespace Overtone.Pilot.Core.Execution;

/// <summary>Kilitler kanal kimliğiyle tutulur. Kullanıcı dışında kimse değiştirmez.</summary>
public sealed class LockBook
{
    private readonly HashSet<string> _ids = [];
    private readonly Lock _gate = new();
    public event Action? Changed;

    public bool IsLocked(string trackId) { lock (_gate) return _ids.Contains(trackId); }
    public IReadOnlyList<string> All { get { lock (_gate) return [.. _ids]; } }

    public void Set(string trackId, bool locked)
    {
        lock (_gate) { if (!(locked ? _ids.Add(trackId) : _ids.Remove(trackId))) return; }
        Changed?.Invoke();
    }
}

/// <summary>Durdur bayrağı. Basıldığı anda yeni yazma başlamaz; yalnız kullanıcının yeni onayı kaldırır.</summary>
public sealed class StopGate
{
    private volatile bool _stopped;
    public bool IsStopped => _stopped;
    public void Stop() => _stopped = true;
    public void Rearm() => _stopped = false;
}
