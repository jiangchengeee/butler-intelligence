using System.Runtime.InteropServices;

namespace Butler.Windows.Interop;

/// <summary>通过 Core Audio API 设置系统主音量（0-100）。</summary>
internal static class CoreAudioVolume
{
    private const int ERender = 0;
    private const int EMultimedia = 1;
    private const int ClsCtxAll = 23;

    public static bool TrySetVolume(int percent, out string error)
    {
        error = string.Empty;
        var level = Math.Clamp(percent, 0, 100) / 100f;

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? endpoint = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            var hr = enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device);
            if (hr != 0 || device is null)
            {
                error = $"没有找到默认音频输出设备 (0x{hr:X8})";
                return false;
            }

            var iid = typeof(IAudioEndpointVolume).GUID;
            hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out endpoint);
            if (hr != 0 || endpoint is not IAudioEndpointVolume volume)
            {
                error = $"无法打开音量控制接口 (0x{hr:X8})";
                return false;
            }

            hr = volume.SetMasterVolumeLevelScalar(level, Guid.Empty);
            if (hr != 0)
            {
                error = $"设置音量失败 (0x{hr:X8})";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (endpoint is not null && Marshal.IsComObject(endpoint))
                Marshal.ReleaseComObject(endpoint);
            if (device is not null && Marshal.IsComObject(device))
                Marshal.ReleaseComObject(device);
            if (enumerator is not null && Marshal.IsComObject(enumerator))
                Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);

        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);

        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(
            ref Guid iid,
            int dwClsCtx,
            IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

        int OpenPropertyStore(int stgmAccess, out IntPtr properties);

        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        int GetState(out int state);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr notify);

        int UnregisterControlChangeNotify(IntPtr notify);

        int GetChannelCount(out uint channelCount);

        int SetMasterVolumeLevel(float levelDb, Guid eventContext);

        int SetMasterVolumeLevelScalar(float level, Guid eventContext);

        int GetMasterVolumeLevel(out float levelDb);

        int GetMasterVolumeLevelScalar(out float level);

        int SetChannelVolumeLevel(uint channel, float levelDb, Guid eventContext);

        int SetChannelVolumeLevelScalar(uint channel, float level, Guid eventContext);

        int GetChannelVolumeLevel(uint channel, out float levelDb);

        int GetChannelVolumeLevelScalar(uint channel, out float level);

        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, Guid eventContext);

        int GetMute(out bool mute);

        int GetVolumeStepInfo(out uint step, out uint stepCount);

        int VolumeStepUp(Guid eventContext);

        int VolumeStepDown(Guid eventContext);

        int QueryHardwareSupport(out uint hardwareSupportMask);

        int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
    }
}
