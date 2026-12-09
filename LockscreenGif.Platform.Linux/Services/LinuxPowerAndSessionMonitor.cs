using System;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Core.Abstractions;
using Tmds.DBus.Protocol;

namespace LockscreenGif.Platform.Linux.Services;

/// <summary>
/// Event-driven D-Bus monitor for UPower (battery / power-saver) and systemd-logind (screen lock)
/// using Tmds.DBus.Protocol (no polling timers).
/// </summary>
public sealed class LinuxPowerAndSessionMonitor : IPowerAndSessionProvider, IAsyncDisposable
{
    private readonly Lock _lock = new();
    private DBusConnection? _systemBus;
    private IDisposable? _upowerSub;
    private IDisposable? _powerProfileSub;
    private IDisposable? _loginSub;
    private bool _onBattery;
    private bool _batterySaver;
    private bool _locked;

    public event EventHandler<PowerAndSessionSnapshot>? SnapshotChanged;

    public bool IsConnected { get; private set; }

    public PowerAndSessionSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            return new PowerAndSessionSnapshot(_onBattery, _batterySaver, _locked, IsRemoteSession: false);
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux() || DBusAddress.System is not { } systemAddress)
        {
            return;
        }

        try
        {
            var conn = new DBusConnection(systemAddress);
            await conn.ConnectAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
            _systemBus = conn;
            IsConnected = true;

            await SubscribeUPowerAsync(conn).ConfigureAwait(false);
            await SubscribePowerProfilesAsync(conn).ConfigureAwait(false);
            await SubscribeLogindAsync(conn).ConfigureAwait(false);
        }
        catch
        {
            IsConnected = false;
        }
    }

    private async Task SubscribeUPowerAsync(DBusConnection conn)
    {
        try
        {
            var rule = new MatchRule
            {
                Type = MessageType.Signal,
                Sender = "org.freedesktop.UPower",
                Path = "/org/freedesktop/UPower",
                Interface = "org.freedesktop.DBus.Properties",
                Member = "PropertiesChanged",
            };

#pragma warning disable CS0618 // Tmds.DBus.Protocol 0.95.2 4-arg AddMatchAsync overload
            _upowerSub = await conn.AddMatchAsync<bool?>(
                    rule,
                    (Message message, object? _) =>
                    {
                        var reader = message.GetBodyReader();
                        _ = reader.ReadString();
                        var props = reader.ReadDictionaryOfStringToVariantValue();
                        return props.TryGetValue("OnBattery", out var val) && val.Type == VariantValueType.Bool ? val.GetBool() : null;
                    },
                    (ex, onBatteryVal, _, _) =>
                    {
                        if (ex == null && onBatteryVal.HasValue)
                        {
                            UpdateState(onBattery: onBatteryVal.Value);
                        }
                    },
                    ObserverFlags.None
                )
                .ConfigureAwait(false);
        }
        catch { }
    }

    private async Task SubscribePowerProfilesAsync(DBusConnection conn)
    {
        try
        {
            var rule = new MatchRule
            {
                Type = MessageType.Signal,
                Sender = "org.freedesktop.UPower.PowerProfiles",
                Path = "/org/freedesktop/UPower/PowerProfiles",
                Interface = "org.freedesktop.DBus.Properties",
                Member = "PropertiesChanged",
            };

            _powerProfileSub = await conn.AddMatchAsync<bool?>(
                    rule,
                    (Message message, object? _) =>
                    {
                        var reader = message.GetBodyReader();
                        _ = reader.ReadString();
                        var props = reader.ReadDictionaryOfStringToVariantValue();
                        return props.TryGetValue("ActiveProfile", out var val) && val.Type == VariantValueType.String
                            ? string.Equals(val.GetString(), "power-saver", StringComparison.OrdinalIgnoreCase)
                            : null;
                    },
                    (ex, saverVal, _, _) =>
                    {
                        if (ex == null && saverVal.HasValue)
                        {
                            UpdateState(batterySaver: saverVal.Value);
                        }
                    },
                    ObserverFlags.None
                )
                .ConfigureAwait(false);
        }
        catch { }
    }

    private async Task SubscribeLogindAsync(DBusConnection conn)
    {
        try
        {
            var rule = new MatchRule
            {
                Type = MessageType.Signal,
                Sender = "org.freedesktop.login1",
                Interface = "org.freedesktop.login1.Session",
            };

            _loginSub = await conn.AddMatchAsync<bool?>(
                    rule,
                    (Message message, object? _) =>
                        message.MemberAsString switch
                        {
                            "Lock" => true,
                            "Unlock" => false,
                            _ => (bool?)null,
                        },
                    (ex, lockedVal, _, _) =>
                    {
                        if (ex == null && lockedVal.HasValue)
                        {
                            UpdateState(locked: lockedVal.Value);
                        }
                    },
                    ObserverFlags.None
                )
                .ConfigureAwait(false);
        }
        catch { }
    }

    private void UpdateState(bool? onBattery = null, bool? batterySaver = null, bool? locked = null)
    {
        PowerAndSessionSnapshot snapshot;
        var changed = false;
        lock (_lock)
        {
            if (onBattery.HasValue && _onBattery != onBattery.Value)
            {
                _onBattery = onBattery.Value;
                changed = true;
            }
            if (batterySaver.HasValue && _batterySaver != batterySaver.Value)
            {
                _batterySaver = batterySaver.Value;
                changed = true;
            }
            if (locked.HasValue && _locked != locked.Value)
            {
                _locked = locked.Value;
                changed = true;
            }
            snapshot = new PowerAndSessionSnapshot(_onBattery, _batterySaver, _locked, IsRemoteSession: false);
        }

        if (changed)
        {
            SnapshotChanged?.Invoke(this, snapshot);
        }
    }

    public ValueTask DisposeAsync()
    {
        _upowerSub?.Dispose();
        _powerProfileSub?.Dispose();
        _loginSub?.Dispose();
        _systemBus?.Dispose();
        return ValueTask.CompletedTask;
    }
}
