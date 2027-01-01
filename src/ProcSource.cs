using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace UsageTracker
{
    /// <summary>프로세스 하나를 읽은 값.</summary>
    sealed class ProcSample
    {
        public uint Pid, ParentPid;
        public long Created;     // 시작 시각 (FILETIME)
        public long Cpu;         // 시작한 뒤 쓴 CPU 시간 (100ns, 코어마다 더한 값)
        public long Ram;         // 작업 관리자의 "메모리"와 같은 값 (전용 작업 집합, 바이트)
        public string Name;      // 실행 파일 이름 (All만 채운다)
        public string Path;      // 실행 파일 경로 (Open만 채운다. All로 읽은 것은 PathOf로 묻는다)
        public IntPtr Handle;    // Open이 연 핸들. 부른 쪽이 Close로 닫는다
    }

    /// <summary>GPU 엔진 하나가 지금까지 바빴던 시간.</summary>
    struct GpuEngine
    {
        public string Key;       // 어댑터와 엔진 번호
        public bool Video;       // 영상 디코드·인코드·처리·코덱 엔진
        public long Busy;        // 100ns
    }

    /// <summary>PC 전체의 누적값. 두 번 읽은 차이로 사용률을 구한다.</summary>
    sealed class PcSample
    {
        public long CpuIdle, CpuTotal;   // 모든 코어를 더한 시간 (100ns)
        public List<GpuEngine> Gpu = new List<GpuEngine>();
    }

    /// <summary>ProcMonitor가 쓰는 바깥 세계 (프로세스·GPU). 자체 시험에서 가짜로 바꿔 끼운다.</summary>
    interface IProcSource
    {
        List<ProcSample> All();                                     // 모든 프로세스 (1분마다). 읽지 못하면 빈 목록
        HashSet<uint> Pids();                                       // 프로세스 번호만 (10초마다. All보다 훨씬 가볍다). 다음에 부를 때까지만 쓴다
        ProcSample Open(uint pid);                                  // 프로세스 하나. 열 수 없거나(SYSTEM 등) 경로를 모르면 null
        bool Ended(IntPtr handle, out long end, out long cpu);      // 끝난 프로세스면 끝난 시각과 쓴 CPU
        void Close(IntPtr handle);
        string PathOf(uint pid);                                    // 실행 파일 경로. 없으면 null
        HashSet<uint> WindowPids();                                 // 보이는 창이 있는 프로세스
        PcSample Pc();
        void ForgetGpu();                                           // 절전에서 돌아왔을 때: GPU를 다시 찾는다
    }

    /// <summary>실제 Windows 구현. 모두 관리자 권한 없이 읽는다.</summary>
    sealed class RealProcSource : IProcSource
    {
        readonly Func<HashSet<uint>> windowPids;

        public RealProcSource(Func<HashSet<uint>> windowPids) { this.windowPids = windowPids; }

        public HashSet<uint> WindowPids() { return windowPids(); }

        // ---------- 프로세스 ----------

        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int needed);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int needed);
        [DllImport("psapi.dll")] static extern bool EnumProcesses([Out] uint[] ids, int bytes, out int needed);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint QueryDosDevice(string drive, StringBuilder target, int max);

        int allBytes = 1 << 20;   // 지난번에 필요했던 크기

        public List<ProcSample> All()
        {
            var list = new List<ProcSample>();
            IntPtr buf = IntPtr.Zero;
            try
            {
                int status, needed;
                // 크기를 물은 뒤 읽는 사이에도 프로세스가 늘 수 있어 몇 번 다시 해 본다. 버퍼는 매번 돌려준다 (1MB쯤이라 들고 있지 않는다)
                for (int i = 0; ; i++)
                {
                    buf = Marshal.AllocHGlobal(allBytes);
                    status = NtQuerySystemInformation(5 /*SystemProcessInformation*/, buf, allBytes, out needed);
                    if (status != unchecked((int)0xC0000004) /*STATUS_INFO_LENGTH_MISMATCH*/ || i == 4) break;
                    Marshal.FreeHGlobal(buf); buf = IntPtr.Zero;
                    allBytes = Math.Max(needed, allBytes) + 65536;
                }
                if (status != 0) return list;
                for (int at = 0; ;)
                {
                    IntPtr p = buf + at;
                    int nameBytes = Marshal.ReadInt16(p, 0x38) & 0xFFFF;
                    IntPtr name = Marshal.ReadIntPtr(p, 0x40);
                    list.Add(new ProcSample
                    {
                        Pid = (uint)Marshal.ReadInt64(p, 0x50), ParentPid = (uint)Marshal.ReadInt64(p, 0x58),
                        Created = Marshal.ReadInt64(p, 0x20), Cpu = Marshal.ReadInt64(p, 0x28) + Marshal.ReadInt64(p, 0x30),
                        Ram = Marshal.ReadInt64(p, 0x08), Name = name == IntPtr.Zero ? "" : Marshal.PtrToStringUni(name, nameBytes / 2)
                    });
                    int next = Marshal.ReadInt32(p, 0);
                    if (next == 0) return list;
                    at += next;
                }
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        }

        uint[] ids = new uint[1024];
        readonly HashSet<uint> pids = new HashSet<uint>();

        public HashSet<uint> Pids()
        {
            pids.Clear();
            int bytes;
            while (true)
            {
                if (!EnumProcesses(ids, ids.Length * 4, out bytes)) return pids;
                if (bytes < ids.Length * 4) break;
                ids = new uint[ids.Length * 2];   // 꽉 찼으면 더 있을 수 있다
            }
            for (int i = 0; i < bytes / 4; i++) pids.Add(ids[i]);
            return pids;
        }

        public ProcSample Open(uint pid)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            var s = new ProcSample { Pid = pid, Handle = h };
            long exit, kernel, user;
            IntPtr info = Marshal.AllocHGlobal(48);   // PROCESS_BASIC_INFORMATION
            try
            {
                int needed;
                if (Native.GetProcessTimes(h, out s.Created, out exit, out kernel, out user)
                    && NtQueryInformationProcess(h, 0 /*ProcessBasicInformation*/, info, 48, out needed) == 0
                    && (s.Path = ImagePath(h)) != null)
                {
                    s.Cpu = kernel + user;
                    s.ParentPid = (uint)Marshal.ReadInt64(info, 40);
                    return s;
                }
            }
            finally { Marshal.FreeHGlobal(info); }
            Native.CloseHandle(h);
            return null;
        }

        public bool Ended(IntPtr handle, out long end, out long cpu)
        {
            long created, kernel, user;
            cpu = 0;
            if (!Native.GetProcessTimes(handle, out created, out end, out kernel, out user)) return false;
            cpu = kernel + user;
            return end != 0;
        }

        public void Close(IntPtr handle) { Native.CloseHandle(handle); }

        static string ImagePath(IntPtr process)
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return Native.QueryFullProcessImageName(process, 0, sb, ref size) && size > 0 ? sb.ToString() : null;
        }

        /// <summary>
        /// 실행 파일 경로. 열 수 없는 프로세스(SYSTEM·보호 프로세스)는 번호만으로 물어본다.
        /// 커널 프로세스 등은 성공하면서도 경로가 아닌 이름("Registry")만 돌려주므로, \로 시작하지 않으면 경로가 없는 것으로 본다.
        /// </summary>
        public string PathOf(uint pid)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                string path = ImagePath(h);
                Native.CloseHandle(h);
                if (path != null) return path;
            }
            const int max = 65534;   // UNICODE_STRING의 한도
            IntPtr text = Marshal.AllocHGlobal(max), info = Marshal.AllocHGlobal(24);
            try
            {
                int needed;
                Marshal.WriteInt64(info, 0, pid);
                Marshal.WriteInt64(info, 8, 0);
                Marshal.WriteInt16(info, 10, unchecked((short)max));   // MaximumLength
                Marshal.WriteIntPtr(info, 16, text);
                if (NtQuerySystemInformation(88 /*SystemProcessIdInformation*/, info, 24, out needed) != 0) return null;
                string image = Marshal.PtrToStringUni(text, (Marshal.ReadInt16(info, 8) & 0xFFFF) / 2);
                return image.StartsWith("\\", StringComparison.Ordinal) ? DosPath(image) : null;
            }
            finally { Marshal.FreeHGlobal(info); Marshal.FreeHGlobal(text); }
        }

        List<KeyValuePair<string, string>> drives;   // "\Device\HarddiskVolume3\" → "C:\"

        /// <summary>장치 경로(\Device\HarddiskVolume3\...)를 드라이브 경로로. 맞는 드라이브가 없으면 그대로 둔다.</summary>
        string DosPath(string path)
        {
            for (int i = 0; i < 2; i++)
            {
                if (drives == null || i == 1)   // 그사이 연결한 드라이브일 수 있으니 한 번은 다시 읽는다
                {
                    drives = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("\\Device\\Mup\\", "\\\\") };
                    var sb = new StringBuilder(1024);
                    for (char d = 'A'; d <= 'Z'; d++)
                        if (QueryDosDevice(d + ":", sb, sb.Capacity) > 0) drives.Add(new KeyValuePair<string, string>(sb + "\\", d + ":\\"));
                }
                foreach (var kv in drives)
                    if (path.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value + path.Substring(kv.Key.Length);
            }
            return path;
        }

        // ---------- PC 전체 ----------

        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        public PcSample Pc()
        {
            var s = new PcSample();
            long idle, kernel, user;
            if (GetSystemTimes(out idle, out kernel, out user)) { s.CpuIdle = idle; s.CpuTotal = kernel + user; }   // kernel에 idle이 들어 있다
            try { ReadGpu(s.Gpu); }
            catch (Exception ex) { if (!gpuFailed) { gpuFailed = true; ErrorLog.Write("gpu", ex); } }
            return s;
        }

        // ---------- GPU: 작업 관리자가 쓰는 D3DKMT (성능 카운터는 예약 메모리가 5MB쯤 늘어 쓰지 않는다) ----------

        struct EnumAdapters { public uint Count; public IntPtr Adapters; }
        struct AdapterInfo { public uint Handle; public int Type; public IntPtr Data; public int Size; }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref EnumAdapters e);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref AdapterInfo q);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryStatistics(IntPtr q);

        sealed class Engine { public long Luid; public int Node; public bool Video; public string Key; }

        const int StatBytes = 4096;   // D3DKMT_QUERYSTATISTICS보다 넉넉하게
        List<Engine> engines;         // 읽을 수 있는 엔진들 (null = 다시 찾아야 함)
        long enginesFoundAt;
        bool gpuFailed;

        public void ForgetGpu() { engines = null; }

        void ReadGpu(List<GpuEngine> result)
        {
            if (gpuFailed) return;
            if (engines == null || Clock.Ts() - enginesFoundAt > Clock.MsToTs(3600 * 1000)) { engines = FindEngines(); enginesFoundAt = Clock.Ts(); }
            IntPtr buf = Marshal.AllocHGlobal(StatBytes);
            try
            {
                foreach (var e in engines)
                {
                    if (!Statistics(buf, 5 /*NODE*/, e.Luid, e.Node)) { engines = null; return; }   // 드라이버가 바뀌었을 수 있다: 다음에 다시 찾는다
                    result.Add(new GpuEngine { Key = e.Key, Video = e.Video, Busy = Marshal.ReadInt64(buf, 24) });
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        /// <summary>어댑터마다 엔진을 찾는다. 사용 시간을 읽지 못하는 어댑터(소프트웨어 표시 장치 등)는 뺀다.</summary>
        static List<Engine> FindEngines()
        {
            var found = new List<Engine>();
            const int row = 20;   // D3DKMT_ADAPTERINFO: 핸들, LUID(8), 소스 수, BOOL
            var all = new EnumAdapters();
            if (D3DKMTEnumAdapters2(ref all) != 0 || all.Count == 0) return found;
            IntPtr list = Marshal.AllocHGlobal((int)all.Count * row), stat = Marshal.AllocHGlobal(StatBytes), meta = Marshal.AllocHGlobal(MetaBytes);
            try
            {
                all.Adapters = list;
                if (D3DKMTEnumAdapters2(ref all) != 0) return found;
                for (int i = 0; i < all.Count; i++)
                {
                    uint handle = (uint)Marshal.ReadInt32(list, i * row);
                    try
                    {
                        long luid = (uint)Marshal.ReadInt32(list, i * row + 4) | ((long)Marshal.ReadInt32(list, i * row + 8) << 32);
                        if (!Statistics(stat, 0 /*ADAPTER*/, luid, 0)) continue;
                        int nodes = Marshal.ReadInt32(stat, 28);
                        for (int n = 0; n < nodes; n++)
                            if (Statistics(stat, 5 /*NODE*/, luid, n))
                                found.Add(new Engine { Luid = luid, Node = n, Video = IsVideo(handle, n, meta), Key = luid.ToString("x") + "/" + n });
                    }
                    finally { D3DKMTCloseAdapter(ref handle); }
                }
            }
            finally { Marshal.FreeHGlobal(meta); Marshal.FreeHGlobal(stat); Marshal.FreeHGlobal(list); }
            return found;
        }

        static bool Statistics(IntPtr buf, int type, long luid, int node)
        {
            for (int i = 0; i < StatBytes; i += 8) Marshal.WriteInt64(buf, i, 0);
            Marshal.WriteInt32(buf, 0, type);
            Marshal.WriteInt64(buf, 4, luid);
            Marshal.WriteInt32(buf, 800, node);
            return D3DKMTQueryStatistics(buf) == 0;
        }

        const int MetaBytes = 78;   // D3DKMT_NODEMETADATA (빈틈없이 붙은 구조체라 크기가 정확해야 한다)

        /// <summary>영상 엔진인지 (DXGK_ENGINE_TYPE 2 디코드, 3 인코드, 4 처리, 9 코덱). 읽지 못하면 아닌 것으로 본다: 그래프에서 빠지지 않게.</summary>
        static bool IsVideo(uint handle, int node, IntPtr meta)
        {
            for (int i = 0; i < MetaBytes; i++) Marshal.WriteByte(meta, i, 0);
            Marshal.WriteInt32(meta, 0, node);
            var q = new AdapterInfo { Handle = handle, Type = 25 /*KMTQAITYPE_NODEMETADATA*/, Data = meta, Size = MetaBytes };
            if (D3DKMTQueryAdapterInfo(ref q) != 0) return false;
            int type = Marshal.ReadInt32(meta, 4);
            return type == 2 || type == 3 || type == 4 || type == 9;
        }
    }
}
