using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace UsageTracker
{
    /// <summary>
    /// 지금 실제로 소리를 내고 있는 프로세스를 찾는다. 1분에 한 번만 호출한다.
    /// 세션 상태가 Active여도 소리 크기(peak)가 0이면 소리를 내지 않는 것으로 본다
    /// (Discord·게임처럼 조용히 세션만 열어 두는 앱 때문에 자리 비움이 안 걸리는 문제 방지).
    /// </summary>
    static class Audio
    {
        static readonly Guid MMDeviceEnumeratorClsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        const float SilenceLevel = 0.0001f;

        /// <summary>진단용 (--probe): 모든 세션의 pid·상태·소리 크기.</summary>
        public static List<string> Describe()
        {
            var lines = new List<string>();
            ForEachSession(false,
                (dev, pid, state, peak) => lines.Add("device " + dev + " pid " + pid + " state " + state + " peak " + peak.ToString("0.0000")),
                ex => lines.Add("error: " + ex.Message));
            return lines;
        }

        public static HashSet<uint> ActivePids()
        {
            var result = new HashSet<uint>();
            ForEachSession(true, (dev, pid, state, peak) =>
            {
                if (peak >= 0 && peak < SilenceLevel) return;
                if (pid != 0) result.Add(pid);
            }, ex => ErrorLog.Write("audio", ex));
            return result;
        }

        static void ForEachSession(bool activeOnly, Action<uint, uint, int, float> onSession, Action<Exception> onError)
        {
            object enumObj = null; IMMDeviceCollection devices = null;
            try
            {
                enumObj = Activator.CreateInstance(Type.GetTypeFromCLSID(MMDeviceEnumeratorClsid));
                ((IMMDeviceEnumerator)enumObj).EnumAudioEndpoints(0 /*eRender*/, 1 /*DEVICE_STATE_ACTIVE*/, out devices);
                if (devices == null) return;
                uint count; devices.GetCount(out count);
                var iid = typeof(IAudioSessionManager2).GUID;
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null; object mgrObj = null; IAudioSessionEnumerator sessions = null;
                    try
                    {
                        devices.Item(i, out dev);
                        if (dev == null) continue;
                        dev.Activate(ref iid, 1 /*CLSCTX_INPROC_SERVER*/, IntPtr.Zero, out mgrObj);
                        if (mgrObj == null) continue;
                        ((IAudioSessionManager2)mgrObj).GetSessionEnumerator(out sessions);
                        if (sessions == null) continue;
                        int n; sessions.GetCount(out n);
                        for (int s = 0; s < n; s++)
                        {
                            object ctlObj = null;
                            try
                            {
                                sessions.GetSession(s, out ctlObj);
                                var ctl = ctlObj as IAudioSessionControl2;
                                if (ctl == null) continue;
                                int state; ctl.GetState(out state);
                                if (activeOnly && state != 1 /*AudioSessionStateActive*/) continue;
                                float peak = -1;
                                var meter = ctlObj as IAudioMeterInformation;
                                float p;
                                if (meter != null && meter.GetPeakValue(out p) == 0) peak = p;
                                uint pid; ctl.GetProcessId(out pid);
                                onSession(i, pid, state, peak);
                            }
                            finally { Release(ctlObj); }
                        }
                    }
                    finally { Release(sessions); Release(mgrObj); Release(dev); }
                }
            }
            catch (Exception ex) { onError(ex); }
            finally { Release(devices); Release(enumObj); }
        }

        static void Release(object o)
        {
            if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }
    }

    // ---------- WASAPI COM 인터페이스 (vtable 순서 그대로, 필요한 앞부분만) ----------
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    /// <summary>
    /// 소리 판정 기억: 영상 속 잠깐의 정적 때문에 자리 비움으로 넘어가지 않도록,
    /// 최근 window 동안 한 번이라도 소리가 들린 앱은 소리를 내는 중으로 본다.
    /// </summary>
    sealed class AudioMemory
    {
        readonly Dictionary<string, long> lastHeard = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly long windowTs;

        public AudioMemory(long windowTs) { this.windowTs = windowTs; }

        public void Clear() { lastHeard.Clear(); }

        public void Forget(IEnumerable<string> ids)
        {
            if (ids == null) return;
            foreach (var id in ids) lastHeard.Remove(id);
        }

        public HashSet<string> Update(IEnumerable<string> heardNow, long nowTs)
        {
            foreach (var id in heardNow) lastHeard[id] = nowTs;
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stale = new List<string>();
            foreach (var kv in lastHeard)
            {
                if (nowTs - kv.Value <= windowTs) result.Add(kv.Key);
                else stale.Add(kv.Key);
            }
            foreach (var k in stale) lastHeard.Remove(k);
            return result;
        }
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr ctx);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr ctx);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(IntPtr param, IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }
}
