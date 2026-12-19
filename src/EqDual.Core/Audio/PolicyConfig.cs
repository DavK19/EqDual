using System.Runtime.InteropServices;

namespace EqDual.Core.Audio;

/// <summary>
/// Cambia el dispositivo predeterminado de Windows. Windows no ofrece una API pública para esto:
/// se usa la interfaz COM no documentada <c>IPolicyConfig</c> (estable desde Windows 7), la misma que
/// usan AudioDeviceCmdlets, SoundSwitch o EarTrumpet. Queda aislada en esta clase a propósito.
/// </summary>
internal static class PolicyConfig
{
    private enum ERole { Console = 0, Multimedia = 1, Communications = 2 }

    /// <summary>Establece el dispositivo como predeterminado para todos los roles (normal y comunicaciones).</summary>
    public static void SetDefaultDevice(string deviceId)
    {
        var config = (IPolicyConfig)new CPolicyConfigClient();
        try
        {
            foreach (var role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
                Marshal.ThrowExceptionForHR(config.SetDefaultEndpoint(deviceId, role));
        }
        finally
        {
            Marshal.ReleaseComObject(config);
        }
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class CPolicyConfigClient;

    // El orden de los métodos debe coincidir exactamente con la vtable de la interfaz COM.
    // Solo se usa SetDefaultEndpoint; el resto se declara para respetar ese orden.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string deviceId, IntPtr format);
        [PreserveSig] int GetDeviceFormat(string deviceId, bool @default, IntPtr format);
        [PreserveSig] int ResetDeviceFormat(string deviceId);
        [PreserveSig] int SetDeviceFormat(string deviceId, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string deviceId, bool @default, IntPtr defaultPeriod, IntPtr minimumPeriod);
        [PreserveSig] int SetProcessingPeriod(string deviceId, IntPtr period);
        [PreserveSig] int GetShareMode(string deviceId, IntPtr mode);
        [PreserveSig] int SetShareMode(string deviceId, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string deviceId, bool fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue(string deviceId, bool fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ERole role);
        [PreserveSig] int SetEndpointVisibility(string deviceId, bool visible);
    }
}
