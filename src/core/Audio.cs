using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DiscordStreamMute
{
    // One row of the device list: a playback device. A saved entry that covers
    // no active device is a row too, so it can be unpicked: Id is null, Name
    // is the entry, Connected is false.
    internal sealed class DeviceInfo
    {
        public string Id;
        public string Name;
        public bool Connected;

        // Picking this one mutes the call itself (see DevicePicker.IsVoiceChat).
        public bool VoiceChat;

        // The saved entries that cover this device: its own name, or patterns
        // saved in settings.txt.
        public List<string> CoveredBy = new List<string>();

        public bool Picked
        {
            get { return CoveredBy.Count > 0; }
        }
    }

    internal sealed class SessionInfo
    {
        // Windows' name for this one session, which also names its device
        // and process. Set for a session of the apps on a device a scan acts on.
        public string Id;
        public string DeviceId;
        public string Device;
        public bool TargetDevice;
        public string App;
        public bool TargetApp;
        public uint ProcessId;
        public string State;
        public int Volume;
        public bool Muted;
        public bool Changed;
    }

    // One playback device this program is listening on. The COM objects must
    // stay referenced or Windows stops sending notifications.
    internal sealed class Registration
    {
        public string Name;
        public DateTime Created;
        public IAudioSessionManager2 Manager;
        public IAudioSessionEnumerator Sessions;
    }

    // Called by Windows on its own thread when any app opens audio on a device
    // we listen on. It only wakes the main loop, which does the actual work.
    [ComVisible(true)]
    public sealed class SessionListener : IAudioSessionNotification
    {
        private readonly AutoResetEvent signal;

        public SessionListener(AutoResetEvent signal)
        {
            this.signal = signal;
        }

        public int OnSessionCreated(IntPtr newSession)
        {
            signal.Set();
            return 0;
        }
    }

    internal delegate void LogWriter(string message);

    // What a pass does on one playback device: Audio.ActionMute or
    // Audio.ActionUnmute on the apps there, or Audio.ActionNone.
    internal delegate int DeviceAction(string deviceId, string deviceName);

    internal static class Audio
    {
        public const int ActionNone = -1;
        public const int ActionReport = 0;
        public const int ActionMute = 1;
        public const int ActionUnmute = 2;

        private static readonly string[] StateNames = { "Inactive", "Active", "Expired" };

        private delegate void DeviceVisitor(IMMDevice device, string id, string name);

        // Id and name of every active playback device. Unplugged and disabled
        // endpoints are not listed. Measured on this PC: 12 active against 31
        // with them, and the extra 19 are mostly disabled virtual devices and
        // old monitors that would bury the real ones. A device that was picked
        // and is unplugged now still shows up through its saved entry (see
        // DevicePicker.List). NOTPRESENT ghosts are left out in any case.
        public static List<KeyValuePair<string, string>> ActiveDevices()
        {
            List<KeyValuePair<string, string>> results = new List<KeyValuePair<string, string>>();
            ForEachRenderDevice(delegate(IMMDevice device, string id, string name)
            {
                results.Add(new KeyValuePair<string, string>(id, name));
            });
            return results;
        }

        // Unmutes the given apps on the devices with these ids, once. Returns
        // every session it looked at.
        public static List<SessionInfo> UnmuteOn(ICollection<string> deviceIds, IEnumerable<string> appPatterns)
        {
            return Scan(appPatterns, delegate(string id, string name) { return deviceIds.Contains(id) ? ActionUnmute : ActionNone; }, null);
        }

        // Does on each device what actionOn says, to the matching apps, but
        // an unmute leaves a muted session alone when leaveMuted says so.
        // Returns every session on the devices it acted on.
        public static List<SessionInfo> Scan(IEnumerable<string> appPatterns, DeviceAction actionOn, Predicate<SessionInfo> leaveMuted)
        {
            List<SessionInfo> results = new List<SessionInfo>();
            ForEachRenderDevice(delegate(IMMDevice device, string id, string name)
            {
                int action = actionOn(id, name);
                if (action != ActionNone) ScanDevice(device, id, name, true, appPatterns, action, leaveMuted, results);
            });
            return results;
        }

        // Report mode lists the sessions of every playback device. Mute and
        // unmute only look at matching devices and only touch matching apps.
        public static List<SessionInfo> Scan(Settings settings, int action)
        {
            List<SessionInfo> results = new List<SessionInfo>();
            ForEachRenderDevice(delegate(IMMDevice device, string id, string name)
            {
                bool target = MatchesAny(settings.Devices, name);
                if (action != ActionReport && !target) return;
                ScanDevice(device, id, name, target, settings.Apps, action, null, results);
            });
            return results;
        }

        // Makes sure we are listening on every device that exists right now
        // and that a pass acts on, and lets go of devices that disappeared,
        // are left alone now or went stale.
        public static void SyncRegistrations(DeviceAction actionOn, Dictionary<string, Registration> registrations, IAudioSessionNotification listener, TimeSpan renewAfter, LogWriter log)
        {
            List<string> present = new List<string>();
            DateTime now = DateTime.UtcNow;
            ForEachRenderDevice(delegate(IMMDevice device, string id, string name)
            {
                if (actionOn(id, name) == ActionNone) return;
                present.Add(id);

                bool renewing = false;
                Registration existing;
                if (registrations.TryGetValue(id, out existing))
                {
                    if (now - existing.Created < renewAfter) return;
                    // Old registrations are replaced now and then, in case a
                    // restart of the Windows audio service left them dead.
                    // Asking Windows on every pass whether one still works
                    // leaks about 5 KB per call, so that is not done.
                    Drop(existing, listener);
                    registrations.Remove(id);
                    renewing = true;
                }

                Guid iid = typeof(IAudioSessionManager2).GUID;
                object activated;
                // 23 = CLSCTX_ALL
                if (device.Activate(ref iid, 23, IntPtr.Zero, out activated) != 0 || activated == null) return;
                IAudioSessionManager2 manager = (IAudioSessionManager2)activated;
                IAudioSessionEnumerator sessions = null;
                if (manager.RegisterSessionNotification(listener) != 0 ||
                    manager.GetSessionEnumerator(out sessions) != 0 || sessions == null)
                {
                    Release(sessions);
                    Release(manager);
                    return;
                }
                // Windows only starts sending notifications once the sessions
                // have been counted.
                int count;
                sessions.GetCount(out count);

                Registration registration = new Registration();
                registration.Name = name;
                registration.Manager = manager;
                registration.Sessions = sessions;
                registration.Created = now;
                registrations[id] = registration;
                if (!renewing) log("Listening on " + name);
            });

            List<string> gone = new List<string>();
            foreach (string id in registrations.Keys)
            {
                if (!present.Contains(id)) gone.Add(id);
            }
            foreach (string id in gone)
            {
                log("Stopped listening on " + registrations[id].Name + " (gone or no longer picked)");
                Drop(registrations[id], listener);
                registrations.Remove(id);
            }
        }

        // Stops listening everywhere, as the watcher ends.
        public static void DropRegistrations(Dictionary<string, Registration> registrations, IAudioSessionNotification listener)
        {
            foreach (Registration registration in registrations.Values) Drop(registration, listener);
            registrations.Clear();
        }

        private static void Drop(Registration registration, IAudioSessionNotification listener)
        {
            try { registration.Manager.UnregisterSessionNotification(listener); } catch { }
            Release(registration.Sessions);
            Release(registration.Manager);
        }

        // Set by the test build only: called before every walk over the
        // playback devices, and may throw to make Windows audio fail there.
        internal static Action WalkHook = null;

        // Whether an exception from a walk over the playback devices means
        // that Windows audio did not answer, and not some other failure.
        public static bool DidNotAnswer(Exception ex)
        {
            return ex is COMException || ex is InvalidCastException;
        }

        private static void ForEachRenderDevice(DeviceVisitor visit)
        {
            if (WalkHook != null) WalkHook();
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
            IMMDeviceCollection devices = null;
            try
            {
                // 0 = eRender (playback), 1 = DEVICE_STATE_ACTIVE
                int hr = enumerator.EnumAudioEndpoints(0, 1, out devices);
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                uint count;
                devices.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        if (devices.Item(i, out device) != 0 || device == null) continue;
                        string id;
                        device.GetId(out id);
                        visit(device, id ?? "", FriendlyName(device));
                    }
                    finally { Release(device); }
                }
            }
            finally
            {
                Release(devices);
                Release(enumerator);
            }
        }

        private static void ScanDevice(IMMDevice device, string id, string name, bool target, IEnumerable<string> appPatterns, int action, Predicate<SessionInfo> leaveMuted, List<SessionInfo> results)
        {
            Guid iid = typeof(IAudioSessionManager2).GUID;
            object activated;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out activated) != 0 || activated == null) return;
            IAudioSessionManager2 manager = (IAudioSessionManager2)activated;
            IAudioSessionEnumerator sessions = null;
            try
            {
                if (manager.GetSessionEnumerator(out sessions) != 0 || sessions == null) return;
                int count;
                sessions.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 control = null;
                    try
                    {
                        if (sessions.GetSession(i, out control) != 0 || control == null) continue;

                        uint pid;
                        control.GetProcessId(out pid);
                        bool systemSounds = control.IsSystemSoundsSession() == 0;
                        int state;
                        control.GetState(out state);

                        // Same COM object, second interface. Released once below.
                        ISimpleAudioVolume volume = (ISimpleAudioVolume)control;
                        bool muted;
                        volume.GetMute(out muted);
                        float level;
                        volume.GetMasterVolume(out level);

                        SessionInfo info = new SessionInfo();
                        info.DeviceId = id;
                        info.Device = name;
                        info.TargetDevice = target;
                        info.App = systemSounds ? "System Sounds" : ProcessName(pid);
                        info.TargetApp = !systemSounds && MatchesAny(appPatterns, info.App);
                        info.ProcessId = pid;
                        info.State = state >= 0 && state < StateNames.Length ? StateNames[state] : state.ToString();
                        info.Volume = (int)Math.Round(level * 100);

                        if (target && info.TargetApp)
                        {
                            string session;
                            info.Id = control.GetSessionInstanceIdentifier(out session) == 0 && session != null ? session : id + "|" + pid;
                            Guid context = Guid.Empty;
                            if (action == ActionMute && !muted)
                            {
                                // Read back, so a mute that Windows accepted
                                // and did not apply is seen: the watcher
                                // counts a pass that leaves one as failed.
                                info.Changed = volume.SetMute(true, ref context) == 0 && volume.GetMute(out muted) == 0 && muted;
                            }
                            else if (action == ActionUnmute && muted && (leaveMuted == null || !leaveMuted(info)))
                            {
                                // Read back here too: a pause must not say
                                // "nothing is muted" on Windows' word alone.
                                info.Changed = volume.SetMute(false, ref context) == 0 && volume.GetMute(out muted) == 0 && !muted;
                            }
                        }

                        info.Muted = muted;
                        results.Add(info);
                    }
                    catch (InvalidCastException) { }
                    finally { Release(control); }
                }
            }
            finally
            {
                Release(sessions);
                Release(manager);
            }
        }

        private static string FriendlyName(IMMDevice device)
        {
            IPropertyStore store = null;
            try
            {
                // 0 = STGM_READ
                if (device.OpenPropertyStore(0, out store) != 0 || store == null) return "";
                PROPERTYKEY key = new PROPERTYKEY();
                key.fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");
                key.pid = 14; // PKEY_Device_FriendlyName
                PROPVARIANT value;
                if (store.GetValue(ref key, out value) != 0) return "";
                try
                {
                    // 31 = VT_LPWSTR
                    return value.vt == 31 ? CleanName(Marshal.PtrToStringUni(value.pointer) ?? "") : "";
                }
                finally { PropVariantClear(ref value); }
            }
            finally { Release(store); }
        }

        // Windows numbers a device when it has seen another copy of it, as in
        // "2- Elgato Wave:XLR (Elgato Virtual Audio)" and "Headphones (2- Elgato
        // Wave:XLR)". The number comes and goes with driver reinstalls and USB
        // ports, so a saved name that contains it stops matching. It is removed
        // from every name on the way in (from Windows, settings.txt and the
        // command line), and nothing else in the program ever sees it.
        public static string CleanName(string name)
        {
            name = name.Trim();
            StringBuilder clean = null;
            int copied = 0;
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && name[i - 1] != '(') continue;
                int end = i;
                while (end < name.Length && name[end] >= '0' && name[end] <= '9') end++;
                if (end == i || end + 1 >= name.Length || name[end] != '-' || name[end + 1] != ' ') continue;

                if (clean == null) clean = new StringBuilder(name.Length);
                clean.Append(name, copied, i - copied);
                copied = end + 2;
                i = copied - 1;
            }
            return clean == null ? name : clean.Append(name, copied, name.Length - copied).ToString();
        }

        // File name of the process without ".exe", for example "Discord".
        private static string ProcessName(uint pid)
        {
            // 0x1000 = PROCESS_QUERY_LIMITED_INFORMATION
            IntPtr process = OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return "(exited)";
            try
            {
                StringBuilder path = new StringBuilder(1024);
                uint size = (uint)path.Capacity;
                if (!QueryFullProcessImageName(process, 0, path, ref size)) return "(unknown)";
                return Path.GetFileNameWithoutExtension(path.ToString());
            }
            finally { CloseHandle(process); }
        }

        public static bool MatchesAny(IEnumerable<string> patterns, string value)
        {
            foreach (string pattern in patterns)
            {
                if (!string.IsNullOrEmpty(pattern) && Matches(pattern, value ?? "")) return true;
            }
            return false;
        }

        // Case-insensitive match where * is any run of characters and ? is one.
        public static bool Matches(string pattern, string text)
        {
            int p = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
                {
                    p++;
                    t++;
                }
                else if (star != -1)
                {
                    p = star + 1;
                    t = ++mark;
                }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        private static void Release(object comObject)
        {
            if (comObject == null) return;
            try { Marshal.ReleaseComObject(comObject); } catch { }
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT value);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref uint size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }

    // ---- COM declarations ---------------------------------------------------
    // Interfaces only declare the vtable slots up to the last one that is used.

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionNotification
    {
        [PreserveSig] int OnSessionCreated(IntPtr newSession);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int UnusedGetAudioSessionControl();
        [PreserveSig] int UnusedGetSimpleAudioVolume();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification notification);
        [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification notification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int UnusedGetDisplayName();
        [PreserveSig] int UnusedSetDisplayName();
        [PreserveSig] int UnusedGetIconPath();
        [PreserveSig] int UnusedSetIconPath();
        [PreserveSig] int UnusedGetGroupingParam();
        [PreserveSig] int UnusedSetGroupingParam();
        [PreserveSig] int UnusedRegisterAudioSessionNotification();
        [PreserveSig] int UnusedUnregisterAudioSessionNotification();
        [PreserveSig] int UnusedGetSessionIdentifier();
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
