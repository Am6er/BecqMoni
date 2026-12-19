using System;
using System.Diagnostics;
using System.Windows.Forms;
using System.Xml.Serialization;
using BecquerelMonitor.Properties;

namespace BecquerelMonitor
{
    public partial class AtomSpectraTcpDeviceConfig
    {
        // only the address and the MAC: the rest of the profile stays as it is
        internal void TakeBoardPlace(AtomSpectraTcpDeviceConfig found)
        {
            Host = found.Host;
            TcpPort = found.TcpPort;
            RestPort = found.RestPort;
            RestUrl = found.RestUrl;
            BoardMac = found.BoardMac;
            RestModelUnknown = found.RestModelUnknown;
            BoardType = found.BoardType;
            BoardCapabilities = found.BoardCapabilities;
            WaveshareFirmware = found.WaveshareFirmware;
            WaveshareLan = found.WaveshareLan;
            WaveshareWifi = found.WaveshareWifi;
        }

        internal bool SameAddress(AtomSpectraTcpDeviceConfig other)
        {
            return (Host ?? "") == (other.Host ?? "")
                && TcpPort == other.TcpPort
                && RestPort == other.RestPort
                && (RestUrl ?? "") == (other.RestUrl ?? "");
        }

        internal bool SamePlace(AtomSpectraTcpDeviceConfig other)
        {
            return SameAddress(other) && (BoardMac ?? "") == (other.BoardMac ?? "")
                && BoardType == other.BoardType && BoardCapabilities == other.BoardCapabilities
                && WaveshareFirmware == other.WaveshareFirmware
                && WaveshareLan == other.WaveshareLan && WaveshareWifi == other.WaveshareWifi;
        }
    }

    public partial class AtomSpectraTcpDeviceController
    {
        // ConfirmClear has already compared the board for this Clear
        private ResultData boardCheckedFor;

        // The profile belongs to a board, not to an address. false: another board answers there and the user did not take it.
        private static bool FindBoard(ResultData r, AtomSpectraTcpDeviceConfig config)
        {
            // a copy: the worker thread never changes the profile in use
            var found = (AtomSpectraTcpDeviceConfig)config.Clone();
            var place = Locate(found);
            if (place == AtomSpectraBoardLocator.Place.OtherBoard)
            {
                // the board may have been replaced at the same address: only the user knows
                if (!AppUi.HasWindows || !AppUi.AskYesNo(Resources.MSGAtomSpectraOtherBoardAsk, "", MessageBoxIcon.Warning, true)) return false;
                found.ForgetBoard();
                place = Locate(found);
            }
            if (place == AtomSpectraBoardLocator.Place.Unknown && (config.RequiresDeviceMac || found.RequiresDeviceMac)) return false;
            // A failed model probe must affect this run even when the saved address is unchanged.
            config.RestModelUnknown = found.RestModelUnknown;
            if (place == AtomSpectraBoardLocator.Place.Learned || place == AtomSpectraBoardLocator.Place.Moved
                || (place == AtomSpectraBoardLocator.Place.Known && !config.SamePlace(found)))
            {
                config.TakeBoardPlace(found);
                DeviceConfigInfo profile;
                var manager = DeviceConfigManager.GetInstance();
                if (manager.DeviceConfigMap.TryGetValue(r.DeviceConfig.Guid ?? "", out profile)) manager.SaveBoardPlace(profile, found);
            }
            return true;
        }

        private static AtomSpectraBoardLocator.Place Locate(AtomSpectraTcpDeviceConfig found)
        {
            return AtomSpectraRestUi.RunWithWait(() => AtomSpectraBoardLocator.LocateForCommand(found), AtomSpectraBoardLocator.Place.Unknown);
        }

        // An open acquisition keeps its board; before any other command the board is compared again: the address may have been given to another one.
        private bool BoardIsOurs(ResultData r, AtomSpectraTcpDeviceConfig config)
        {
            return (session != null && session.IsOpen) || FindBoard(r, config);
        }

        private bool ClearIsOurs(ResultData r, AtomSpectraTcpDeviceConfig config)
        {
            if (BoardIsOurs(r, config)) return true;
            AtomSpectraTcpLog.Warn("Session", "Clear: another board answers, nothing is sent");
            AppUi.Report(Resources.ERRAtomSpectraOtherBoard, "", MessageBoxIcon.Warning);
            return false;
        }
    }

    public partial class DeviceConfigManager
    {
        // Only the address and the MAC are written. Not SaveConfig: its event gives the open spectra the settings of the device anew.
        internal void SaveBoardPlace(DeviceConfigInfo profile, AtomSpectraTcpDeviceConfig found)
        {
            var tcp = profile.InputDeviceConfig as AtomSpectraTcpDeviceConfig;
            if (tcp == null) return;
            tcp.TakeBoardPlace(found);
            try
            {
                Utils.AtomicFileWriter.Write(userDirectoryConfigDevice + profile.Filename, stream => new XmlSerializer(typeof(DeviceConfigInfo)).Serialize(stream, profile));
            }
            catch (Exception ex)
            {
                // found again at the next connection
                Trace.WriteLine("board place not saved: " + ex);
            }
        }
    }
}
