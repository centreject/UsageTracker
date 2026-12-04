using System;
using System.Collections.Generic;

namespace UsageTracker.Ui
{
    /// <summary>
    /// 하루 타임라인의 보기 범위·확대·이동·되돌리기 상태 기계 (WinForms 비의존, 자체 시험 가능).
    /// </summary>
    sealed class TimelineViewState
    {
        const double MinSpanMin = 10;

        struct UndoEntry
        {
            public DateTime Start, End;
            public bool WasHome;
        }

        readonly List<UndoEntry> undo = new List<UndoEntry>();

        public DateTime Day { get; private set; }
        public DateTime ViewStart { get; private set; }
        public DateTime ViewEnd { get; private set; }
        public DateTime HomeStart { get; private set; }
        public DateTime HomeEnd { get; private set; }
        public bool UserZoomed { get; private set; }
        public bool CanUndo { get { return undo.Count > 0; } }

        public TimelineViewState()
        {
            Day = DateTime.Today;
            ViewStart = HomeStart = Day;
            ViewEnd = HomeEnd = Day.AddDays(1);
        }

        /// <summary>날짜·구간 갱신. 날짜가 바뀌어 되돌리기 이력이 비워졌으면 true.</summary>
        public bool SetData(DateTime day, List<RawSeg> segs)
        {
            bool sameDay = Day == day.Date;
            Day = day.Date;
            DateTime hs, he;
            ComputeHomeRange(segs, out hs, out he);
            HomeStart = hs; HomeEnd = he;
            bool undoCleared = false;
            if (!sameDay && undo.Count > 0) { undo.Clear(); undoCleared = true; }
            if (!sameDay || !UserZoomed) FitToData();
            return undoCleared;
        }

        /// <summary>기본 보기 범위와 지금 보기를 합친 스크롤바 전체 범위.</summary>
        public void ScrollRange(out DateTime from, out DateTime to)
        {
            from = HomeStart; to = HomeEnd;
            if (ViewStart < from) from = ViewStart;
            if (ViewEnd > to) to = ViewEnd;
        }

        /// <summary>지금 보기가 기본 범위보다 좁아 옮길 곳이 있는지.</summary>
        public bool CanScroll
        {
            get { DateTime a, b; ScrollRange(out a, out b); return UserZoomed && (ViewEnd - ViewStart).TotalSeconds < (b - a).TotalSeconds - 1; }
        }

        /// <summary>정해진 범위로 확대(시간대 막대 클릭·끌어서 확대). 현재와 같은 범위면 중복으로 쌓지 않고 false.</summary>
        public bool ZoomTo(DateTime from, DateTime to)
        {
            DateTime nf, nt;
            Normalize(from, to, out nf, out nt);
            if (nf == ViewStart && nt == ViewEnd) return false;
            PushUndo();
            ViewStart = nf; ViewEnd = nt; UserZoomed = true;
            return true;
        }

        /// <summary>마우스 휠 확대·축소. 기본 보기에서 처음 벗어날 때만 홈 상태를 1회 쌓는다 (되돌리기 스택이 바뀌면 true).</summary>
        public bool ZoomAround(DateTime at, double factor)
        {
            DateTime nf, nt;
            Normalize(at.AddSeconds((ViewStart - at).TotalSeconds * factor),
                at.AddSeconds((ViewEnd - at).TotalSeconds * factor), out nf, out nt);
            if (nf == ViewStart && nt == ViewEnd) return false;
            if (nf == HomeStart && nt == HomeEnd)
            {
                FitToData();
                if (undo.Count > 0 && undo[undo.Count - 1].WasHome) { undo.RemoveAt(undo.Count - 1); return true; }
                return false;
            }
            bool pushed = false;
            if (!UserZoomed) { PushUndo(); pushed = true; }
            ViewStart = nf; ViewEnd = nt; UserZoomed = true;
            return pushed;
        }

        /// <summary>보기 폭은 그대로 두고 시작 시각만 옮긴다 (지정한 범위 안에서).</summary>
        public void PanTo(DateTime start, DateTime rangeFrom, DateTime rangeTo)
        {
            var span = ViewEnd - ViewStart;
            if (start + span > rangeTo) start = rangeTo - span;
            if (start < rangeFrom) start = rangeFrom;
            SetView(start, start + span);
        }

        /// <summary>전체 보기 (기본 범위). 이미 기본 보기면 false.</summary>
        public bool ResetView()
        {
            if (!UserZoomed) return false;
            PushUndo();
            FitToData();
            return true;
        }

        /// <summary>한 단계 되돌리기 (Z). 되돌릴 것이 없으면 false.</summary>
        public bool Undo()
        {
            if (undo.Count == 0) return false;
            var r = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            if (r.WasHome)
            {
                // 확대 중 정시가 지나 HomeEnd가 늘어나도 기본 보기 상태(자동 갱신 포함)로 깔끔하게 돌아간다
                FitToData();
                return true;
            }
            SetView(r.Start, r.End);
            if (ViewStart == HomeStart && ViewEnd == HomeEnd) UserZoomed = false;
            return true;
        }

        void PushUndo()
        {
            undo.Add(new UndoEntry { Start = ViewStart, End = ViewEnd, WasHome = !UserZoomed });
            if (undo.Count > 20)
            {
                // 바닥의 최초 홈(WasHome)은 유지해 되돌리기를 끝까지 누르면 항상 기본 보기로 복귀하게 한다
                undo.RemoveAt(undo[0].WasHome ? 1 : 0);
                if (undo.Count > 1 && undo[0].WasHome && undo[1].WasHome) undo.RemoveAt(1);
            }
        }

        void SetView(DateTime from, DateTime to)
        {
            DateTime nf, nt;
            Normalize(from, to, out nf, out nt);
            ViewStart = nf; ViewEnd = nt;
            UserZoomed = true;
        }

        void Normalize(DateTime from, DateTime to, out DateTime outFrom, out DateTime outTo)
        {
            double span = (to - from).TotalMinutes;
            if (span < MinSpanMin)
            {
                var mid = from.AddMinutes(span / 2);
                from = mid.AddMinutes(-MinSpanMin / 2);
                to = mid.AddMinutes(MinSpanMin / 2);
            }
            if ((to - from).TotalDays >= 1) { from = Day; to = Day.AddDays(1); }
            if (from < Day) { to = to + (Day - from); from = Day; }
            if (to > Day.AddDays(1)) { from = from - (to - Day.AddDays(1)); to = Day.AddDays(1); }
            outFrom = from; outTo = to;
        }

        void ComputeHomeRange(List<RawSeg> segs, out DateTime from, out DateTime to)
        {
            if (segs == null || segs.Count == 0) { from = Day; to = Day.AddDays(1); return; }
            DateTime a = DateTime.MaxValue, b = DateTime.MinValue;
            foreach (var s in segs) { if (s.Start < a) a = s.Start; if (s.End > b) b = s.End; }
            if (a < Day) a = Day;
            if (b > Day.AddDays(1)) b = Day.AddDays(1);
            from = new DateTime(a.Year, a.Month, a.Day, a.Hour, 0, 0);
            to = new DateTime(b.Year, b.Month, b.Day, b.Hour, 0, 0);
            if (to < b) to = to.AddHours(1);
            if ((to - from).TotalHours < 2) to = from.AddHours(2);
            if (to > Day.AddDays(1)) { to = Day.AddDays(1); from = to.AddHours(-2); }
        }

        void FitToData()
        {
            UserZoomed = false;
            ViewStart = HomeStart; ViewEnd = HomeEnd;
        }
    }
}
