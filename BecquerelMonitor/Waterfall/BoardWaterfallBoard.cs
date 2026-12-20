using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using BecquerelMonitor.Properties;

namespace BecquerelMonitor
{
    internal enum BoardWaterfallOutcome { Done, NotSent, Refused, Unknown, OtherBoard }

    internal sealed class BoardWaterfallBoard
    {
        internal const int MinInterval = 5;
        internal const int MaxInterval = 3600;
        // The board answers start/stop only after writing its rows, which can take a minute.
        internal const int CommandMs = 90000;

        internal int StatusTries = 5;
        internal int StatusPauseMs = 2000;

        private AtomSpectraRestClient _rest;
        private long _prevSession;

        internal AtomSpectraTcpDeviceConfig Config { get; private set; }
        internal Func<AtomSpectraTcpDeviceConfig> Source;   // a copy of the saved configuration, null: it was deleted
        internal string Address => _rest == null ? "" : _rest.BaseUrl;
        internal bool ObserveOnly => Config.RestObserveOnly;
        internal AtomSpectraBoardLocator.Place Place { get; private set; }
        internal AtomSpectraWaterfallClient Client { get; private set; }
        internal BoardWaterfallStatus Status { get; private set; }
        internal List<BoardWaterfallSegment> Segments { get; private set; }
        internal string Error { get; private set; }

        internal BoardWaterfallBoard(AtomSpectraTcpDeviceConfig config)
        {
            Config = config;
            Place = AtomSpectraBoardLocator.Place.Unknown;
        }

        // Before every request, on the UI thread: the address and "observe only" may have been changed.
        internal void Renew()
        {
            var saved = Source == null ? null : Source();
            if (saved != null) Config = saved;
        }

        internal bool Connect()
        {
            Place = AtomSpectraBoardLocator.Locate(Config);
            if (Place == AtomSpectraBoardLocator.Place.OtherBoard ||
                (Config.RequiresDeviceMac && Place == AtomSpectraBoardLocator.Place.Unknown))
            {
                _rest = null;
                Client = null;
                Status = null;
                Segments = null;
                return false;
            }

            _rest = AtomSpectraBoardLocator.ClientOf(Config);
            if (_rest == null)
            {
                Client = null;
                Error = "";
                return false;
            }

            Client = new AtomSpectraWaterfallClient(_rest);
            return true;
        }

        internal bool Refresh()
        {
            if (!Connect())
            {
                Status = null;
                Segments = null;
                Error = Place == AtomSpectraBoardLocator.Place.OtherBoard ? "" : Resources.ERRAtomSpectraTcpNoHost;
                return false;
            }

            Status = Client.GetStatus();
            if (Status == null)
            {
                Segments = null;
                Error = Client.Error ?? "";
                return false;
            }

            Segments = Client.GetSegments();
            if (Segments == null)
            {
                Error = Client.Error ?? "";
                return false;
            }

            Error = null;
            return true;
        }

        internal bool ReadDevice(out double[] calibration, out string serial)
        {
            calibration = new double[0];
            serial = null;

            if (!Connect())
                return false;

            AtomSpectraRestResponse resp = _rest.Get("/api/device", 10000, "waterfall");
            if (!resp.Ok)
            {
                Error = resp.UserError;
                return false;
            }

            object parsed;
            try
            {
                parsed = AtomSpectraJson.Parse(resp.Body);
            }
            catch (FormatException)
            {
                return false;
            }

            if (!(parsed is Dictionary<string, object> obj))
                return false;

            if (Config.RequiresDeviceMac &&
                AtomSpectraBoardMac.Compare(Config.BoardMac, AtomSpectraJson.GetString(obj, "mac")) != AtomSpectraBoardMac.Match.Same)
                return false;
            if (!AtomSpectraJson.GetBool(obj, "valid", false))
                return true;

            serial = AtomSpectraJson.GetString(obj, "serial");

            // Missing calib_set counts as set; only an explicit false disables it.
            if (!AtomSpectraJson.GetBool(obj, "calib_set", true))
                return true;

            List<object> arr = AtomSpectraJson.GetArray(obj, "calibration");
            if (arr == null || arr.Count < 2 || arr.Count > 33)
                return true;

            double[] calib = new double[arr.Count];
            bool hasNonZero = false;
            for (int i = 0; i < arr.Count; i++)
            {
                if (!(arr[i] is double d) || double.IsNaN(d) || double.IsInfinity(d))
                    return true;
                calib[i] = d;
                if (i > 0 && d != 0.0)
                    hasNonZero = true;
            }

            if (hasNonZero)
                calibration = calib;

            return true;
        }

        internal BoardWaterfallOutcome SetInterval(int seconds)
        {
            if (seconds < MinInterval || seconds > MaxInterval)
                throw new ArgumentOutOfRangeException(nameof(seconds));

            string body = "{\"interval\":" + seconds.ToString(CultureInfo.InvariantCulture) + "}";
            Func<BoardWaterfallStatus, bool> judge = s => s.IntervalSeconds == seconds;
            return DoCommand("/api/waterfall/config", body, judge, s => s.Recording);   // the rows of one recording keep one interval
        }

        internal BoardWaterfallOutcome Start()
        {
            Func<BoardWaterfallStatus, bool> forbid = s => s.Recording;
            Func<BoardWaterfallStatus, bool> judge = s => s.Recording && s.Session != _prevSession;
            return DoCommand("/api/waterfall/start", "", judge, forbid);
        }

        internal BoardWaterfallOutcome Stop()
        {
            Func<BoardWaterfallStatus, bool> judge = s => !s.Recording;
            return DoCommand("/api/waterfall/stop", "", judge, null);
        }

        private BoardWaterfallOutcome DoCommand(string path, string body,
            Func<BoardWaterfallStatus, bool> judge, Func<BoardWaterfallStatus, bool> forbid)
        {
            if (ObserveOnly)
                throw new InvalidOperationException();

            if (!Connect())
            {
                if (Place == AtomSpectraBoardLocator.Place.OtherBoard)
                    return BoardWaterfallOutcome.OtherBoard;
                Error = Resources.ERRAtomSpectraTcpNoHost;
                return BoardWaterfallOutcome.NotSent;
            }
            if (Place == AtomSpectraBoardLocator.Place.Unknown && AtomSpectraBoardMac.Normalize(Config.BoardMac) != null)
            {
                Error = WaterfallText.Get("BoardNotProved");
                return BoardWaterfallOutcome.NotSent;
            }

            BoardWaterfallStatus fresh = Client.GetStatus();
            if (fresh == null)
            {
                Error = Client.Error ?? "";
                return BoardWaterfallOutcome.NotSent;
            }

            Status = fresh;
            _prevSession = fresh.Session;

            if (forbid != null && forbid(fresh))
                return BoardWaterfallOutcome.Refused;

            AtomSpectraRestResponse resp = _rest.Post(path, body, CommandMs);
            if (resp.NotSent)
            {
                Error = resp.UserText;
                return BoardWaterfallOutcome.NotSent;
            }

            bool gotAny = false;
            for (int i = 0; i < StatusTries; i++)
            {
                if (i > 0)
                    Thread.Sleep(StatusPauseMs);

                BoardWaterfallStatus s = Client.GetStatus();
                if (s != null)
                {
                    gotAny = true;
                    if (judge(s))
                    {
                        Status = s;
                        Error = null;
                        return BoardWaterfallOutcome.Done;
                    }
                }
            }

            if (!gotAny || resp.Status == 0)
            {
                Error = resp.UserText;
                return BoardWaterfallOutcome.Unknown;
            }

            Error = resp.Ok ? "" : resp.UserText;
            return BoardWaterfallOutcome.Refused;
        }
    }
}
