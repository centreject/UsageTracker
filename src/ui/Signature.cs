using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace UsageTracker.Ui
{
    /// <summary>실행 파일의 서명 확인 결과.</summary>
    sealed class SignatureInfo
    {
        public enum Kind { None, Valid, Invalid, NoFile }
        public Kind State;
        public string Signer = "";

        public string Text
        {
            get
            {
                return State == Kind.Valid ? Signer : State == Kind.Invalid ? "올바르지 않음" + (Signer.Length > 0 ? " (" + Signer + ")" : "")
                    : State == Kind.NoFile ? "파일이 없어 확인 못 함" : "서명 없음";
            }
        }
    }

    /// <summary>
    /// 실행 파일을 누가 서명했는지. Windows 기본 파일은 대부분 파일 안이 아니라 카탈로그에 서명이 있어 둘 다 본다.
    /// 인증서 폐기 확인은 인터넷에 접속하므로 하지 않는다. 파일마다 수십–수백 ms 걸릴 수 있어 결과를 proc-sigs.tsv에 적어 두고, 파일이 바뀌면 다시 확인한다.
    /// </summary>
    sealed class SignatureStore
    {
        sealed class Entry { public long Modified, Size; public SignatureInfo Info; }

        readonly string path;
        readonly Dictionary<string, Entry> known = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        DateTime readAt;

        public SignatureStore(string dataDir) { path = Path.Combine(dataDir, ProcFormat.SigFile); }

        /// <summary>적어 둔 결과를 읽는다. 기록 프로그램이 앱 기록을 지우면서 줄을 지웠을 수 있어, 파일이 바뀌었으면 다시 읽는다.</summary>
        void Load()
        {
            DateTime t = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (t == readAt) return;
            readAt = t;
            known.Clear();
            if (t == DateTime.MinValue) return;
            foreach (var line in AtomicFile.ReadLinesShared(path))
            {
                var p = line.Split('\t');
                long modified, size; int kind;
                if (p.Length < 5 || !long.TryParse(p[1], out modified) || !long.TryParse(p[2], out size) || !int.TryParse(p[3], out kind) || kind < 0 || kind > 2) continue;
                known[p[0]] = new Entry { Modified = modified, Size = size, Info = new SignatureInfo { State = (SignatureInfo.Kind)kind, Signer = p[4] } };
            }
        }

        /// <summary>적어 둔 결과가 있으면 그것, 없으면 확인한다 (느릴 수 있으니 화면 스레드에서 부르지 않는다).</summary>
        public SignatureInfo Get(string exe)
        {
            lock (known)
            {
                var fi = new FileInfo(exe);
                if (!fi.Exists) return new SignatureInfo { State = SignatureInfo.Kind.NoFile };
                Load();
                Entry e;
                if (known.TryGetValue(exe, out e) && e.Modified == fi.LastWriteTimeUtc.Ticks && e.Size == fi.Length) return e.Info;
                e = new Entry { Modified = fi.LastWriteTimeUtc.Ticks, Size = fi.Length, Info = Verify(exe) };
                known[exe] = e;
                Save();
                return e.Info;
            }
        }

        void Save()
        {
            try
            {
                var sb = new StringBuilder("V\t1\r\n");
                foreach (var kv in known)
                    sb.Append(SessionFormat.Clean(kv.Key)).Append('\t').Append(kv.Value.Modified).Append('\t').Append(kv.Value.Size).Append('\t')
                      .Append((int)kv.Value.Info.State).Append('\t').Append(SessionFormat.Clean(kv.Value.Info.Signer)).Append("\r\n");
                AtomicFile.WriteAllText(path, sb.ToString());
                readAt = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception ex) { ErrorLog.Write("proc-sigs", ex); }
        }

        // ---------- 확인 ----------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfoW { public int Size; public string Path; public IntPtr File, Subject; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CatalogInfoW { public int Size, Version; public string CatalogPath, MemberTag, MemberPath; public IntPtr File, Hash; public int HashSize; public IntPtr Context, Admin; }
        [StructLayout(LayoutKind.Sequential)]
        struct TrustData { public int Size; public IntPtr Policy, Sip; public int Ui, Revocation, Choice; public IntPtr Info; public int StateAction; public IntPtr State, Url; public int Flags, Context; public IntPtr SignatureSettings; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CatalogPathW { public int Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path; }

        [DllImport("wintrust.dll")] static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem, string hashAlgorithm, IntPtr policy, int flags);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminReleaseContext(IntPtr admin, int flags);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, IntPtr file, ref int size, byte[] hash, int flags);
        [DllImport("wintrust.dll")] static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash, int size, int flags, IntPtr previous);
        [DllImport("wintrust.dll")] static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catalog, int flags);
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] static extern bool CryptCATCatalogInfoFromContext(IntPtr catalog, ref CatalogPathW info, int flags);

        const int NoSignature = unchecked((int)0x800B0100), UnknownSubject = unchecked((int)0x800B0003), UnknownProvider = unchecked((int)0x800B0001);

        internal static SignatureInfo Verify(string exe)
        {
            try
            {
                var file = new FileInfoW { Size = Marshal.SizeOf(typeof(FileInfoW)), Path = exe };
                int status = Trust(1 /*WTD_CHOICE_FILE*/, file);
                if (status == 0) return new SignatureInfo { State = SignatureInfo.Kind.Valid, Signer = SignerOf(exe) };
                if (status != NoSignature && status != UnknownSubject && status != UnknownProvider) return new SignatureInfo { State = SignatureInfo.Kind.Invalid, Signer = SignerOf(exe) };
                return FromCatalog(exe);
            }
            catch (Exception ex) { ErrorLog.Write("signature", ex); return new SignatureInfo(); }
        }

        static int Trust(int choice, object info)
        {
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(info));
            Marshal.StructureToPtr(info, p, false);
            try
            {
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");      // WINTRUST_ACTION_GENERIC_VERIFY_V2
                var d = new TrustData
                {
                    Size = Marshal.SizeOf(typeof(TrustData)), Ui = 2 /*NONE*/, Revocation = 0 /*NONE*/, Choice = choice, Info = p, StateAction = 1 /*VERIFY*/,
                    Flags = 0x10 | 0x1000      // REVOCATION_CHECK_NONE | CACHE_ONLY_URL_RETRIEVAL: 인터넷에 접속하지 않는다
                };
                int status = WinVerifyTrust((IntPtr)(-1), ref action, ref d);
                d.StateAction = 2 /*CLOSE*/;
                WinVerifyTrust((IntPtr)(-1), ref action, ref d);
                return status;
            }
            finally { Marshal.DestroyStructure(p, info.GetType()); Marshal.FreeHGlobal(p); }
        }

        /// <summary>파일의 해시가 Windows에 설치된 카탈로그에 있는지 보고, 있으면 그 카탈로그의 서명을 확인한다.</summary>
        static SignatureInfo FromCatalog(string exe)
        {
            foreach (string algorithm in new[] { "SHA256", "SHA1" })
            {
                IntPtr admin;
                if (!CryptCATAdminAcquireContext2(out admin, IntPtr.Zero, algorithm, IntPtr.Zero, 0)) continue;
                IntPtr catalog = IntPtr.Zero;
                try
                {
                    using (var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        IntPtr h = fs.SafeFileHandle.DangerousGetHandle();
                        int size = 0;
                        CryptCATAdminCalcHashFromFileHandle2(admin, h, ref size, null, 0);
                        if (size == 0) continue;
                        var hash = new byte[size];
                        if (!CryptCATAdminCalcHashFromFileHandle2(admin, h, ref size, hash, 0)) continue;
                        catalog = CryptCATAdminEnumCatalogFromHash(admin, hash, size, 0, IntPtr.Zero);
                        if (catalog == IntPtr.Zero) continue;
                        var info = new CatalogPathW { Size = Marshal.SizeOf(typeof(CatalogPathW)) };
                        if (!CryptCATCatalogInfoFromContext(catalog, ref info, 0)) continue;
                        IntPtr bytes = Marshal.AllocHGlobal(size);
                        try
                        {
                            Marshal.Copy(hash, 0, bytes, size);
                            var c = new CatalogInfoW { Size = Marshal.SizeOf(typeof(CatalogInfoW)), CatalogPath = info.Path, MemberPath = exe, MemberTag = BitConverter.ToString(hash).Replace("-", ""), File = h, Hash = bytes, HashSize = size, Admin = admin };
                            int status = Trust(2 /*WTD_CHOICE_CATALOG*/, c);
                            return new SignatureInfo { State = status == 0 ? SignatureInfo.Kind.Valid : SignatureInfo.Kind.Invalid, Signer = SignerOf(info.Path) };
                        }
                        finally { Marshal.FreeHGlobal(bytes); }
                    }
                }
                finally
                {
                    if (catalog != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
                    CryptCATAdminReleaseContext(admin, 0);
                }
            }
            return new SignatureInfo();
        }

        static string SignerOf(string signedFile)
        {
            try { using (var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(signedFile))) return c.GetNameInfo(X509NameType.SimpleName, false) ?? ""; }
            catch (System.Security.Cryptography.CryptographicException) { return ""; }
        }
    }
}
