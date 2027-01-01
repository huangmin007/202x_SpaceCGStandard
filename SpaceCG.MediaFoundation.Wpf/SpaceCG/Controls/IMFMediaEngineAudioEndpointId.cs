using System;
using System.Runtime.InteropServices;

namespace SpaceCG.Controls
{
    /// <summary>
    /// Media Foundation <c>IMFMediaEngineAudioEndpointId</c> 接口的互操作声明，
    /// 用于对 <c>IMFMediaEngineEx</c> 指定或读取音频端点 ID。
    /// </summary>
    [ComImport]
    [Guid("7a3bac98-0e76-49fb-8c20-8a86fd98eaf2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaEngineAudioEndpointId
    {
        /// <summary>设置音频端点 ID；传 <c>null</c> 恢复系统默认音频端点。</summary>
        /// <param name="pszEndpointId">端点 ID，取自 <see cref="AudioRenderEndpoint.Id"/>。</param>
        /// <returns>HRESULT；成功返回 0。</returns>
        [PreserveSig]
        int SetAudioEndpointId([MarshalAs(UnmanagedType.LPWStr)] string pszEndpointId);

        /// <summary>获取当前音频端点 ID。</summary>
        /// <param name="ppszEndpointId">返回的端点 ID 字符串。</param>
        /// <returns>HRESULT；成功返回 0。</returns>
        [PreserveSig]
        int GetAudioEndpointId([MarshalAs(UnmanagedType.LPWStr)] out string ppszEndpointId);
    }
}
