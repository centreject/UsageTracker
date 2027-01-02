using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace UsageTracker
{
    /// <summary>프로세스 기록 줄을 모았다가 저장할 때 파일에 덧붙인다 (기록 모드만 쓴다). 형식은 ProcFormat.</summary>
    sealed class ProcWriter
    {
        readonly string dir;
        readonly TsvBuffer buffer = new TsvBuffer();
        readonly StringBuilder list = new StringBuilder();   // 아직 쓰지 않은 프로그램 목록 줄

        public ProcWriter(string dataDir) { dir = dataDir; }

        static void Line(StringBuilder sb, params string[] cells)
        {
            for (int i = 0; i < cells.Length; i++) sb.Append(i == 0 ? "" : "\t").Append(cells[i]);
            sb.Append("\r\n");
        }

        StringBuilder Day(DateTime now) { return buffer.For(ProcFormat.DayFile(dir, now)); }

        /// <summary>새 프로그램의 번호·이름·경로 (경로가 없으면 빈칸).</summary>
        public void Program(int id, string name, string path, DateTime seen, bool first)
        {
            Line(list, id.ToString(), SessionFormat.Clean(name), SessionFormat.Clean(path ?? ""), SessionFormat.FormatTime(seen), first ? "1" : "");
        }

        /// <summary>여기서부터 돌고 있는 프로세스를 모두 다시 적는다.</summary>
        public void Begin(DateTime now) { Line(Day(now), "B", ProcFormat.Minute(now)); }

        /// <summary>1분 동안의 프로그램 하나.</summary>
        public void Minute(DateTime now, int id, double cpu, double ramMb, bool window)
        {
            Line(Day(now), "M", ProcFormat.Minute(now), id.ToString(), ProcFormat.Num(cpu), Math.Round(ramMb).ToString(), window ? "1" : "0", "");
        }

        /// <summary>1분 동안의 PC 전체. 읽지 못한 값은 NaN.</summary>
        public void Total(DateTime now, double cpu, double gpu, double gpuVideo, uint idleSec, int cores, bool paused)
        {
            Line(Day(now), "T", ProcFormat.Minute(now), ProcFormat.Num(cpu), ProcFormat.Num(gpu), ProcFormat.Num(gpuVideo), idleSec.ToString(), cores.ToString(), paused ? "1" : "0");
        }

        public void Started(DateTime now, DateTime start, int id, uint pid, int parent)
        {
            Line(Day(now), "S", ProcFormat.Time(start, now), id.ToString(), pid.ToString(), ProcFormat.Parent(parent));
        }

        public void Ended(DateTime now, DateTime end, int id, uint pid, DateTime start, double cpuSec)
        {
            Line(Day(now), "E", ProcFormat.Time(end, now), id.ToString(), pid.ToString(), ProcFormat.Time(start, now), ProcFormat.Num2(cpuSec));
        }

        /// <summary>1시간 요약의 머리: 그 시간의 몇 분부터 몇 분까지를 담았는지.</summary>
        public void Hour(DateTime hour, int fromMinute, int toMinute)
        {
            Line(buffer.For(ProcFormat.SumFile(dir, hour)), "C", ProcFormat.Hour(hour), fromMinute.ToString(), toMinute.ToString());
        }

        public void HourRow(DateTime hour, int id, double cpuSec, double cpuMax, double ramAvg, double ramMax, double backCpuSec, int minutes, int windowMinutes, int cores)
        {
            Line(buffer.For(ProcFormat.SumFile(dir, hour)), "H", ProcFormat.Hour(hour), id.ToString(), ProcFormat.Num2(cpuSec), ProcFormat.Num(cpuMax),
                Math.Round(ramAvg).ToString(), Math.Round(ramMax).ToString(), ProcFormat.Num2(backCpuSec), minutes.ToString(), windowMinutes.ToString(), cores.ToString());
        }

        /// <summary>파일에 쓴다. 번호만 있고 이름을 모르는 기록이 생기지 않게 목록을 먼저 쓴다.</summary>
        public void Flush()
        {
            if (list.Length > 0) { buffer.Append(Path.Combine(dir, ProcFormat.ListFile), list.ToString()); list.Clear(); }
            buffer.Write();
        }

        /// <summary>쓰지 않은 줄을 버린다 (전체 초기화).</summary>
        public void Clear() { list.Clear(); buffer.Clear(); }
    }
}
