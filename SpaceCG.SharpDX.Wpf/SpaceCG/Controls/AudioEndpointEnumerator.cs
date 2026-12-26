using System;
using System.Collections.Generic;
using System.Diagnostics;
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

    /// <summary>
    /// 音频渲染端点（播放设备）信息快照，由 <see cref="AudioEndpointEnumerator.GetRenderEndpoints"/> 返回。
    /// </summary>
    /// <remarks>线程安全：实例为可变数据载体，本身非线程安全；枚举完成后可跨线程只读使用。</remarks>
    public sealed class AudioRenderEndpoint
    {
        /// <summary>端点 ID（<c>IMMDevice::GetId</c> 返回值），用于 <c>SetAudioEndpointId</c>。</summary>
        public string Id { get; set; }

        /// <summary>界面显示名称（<c>PKEY_Device_FriendlyName</c>）。</summary>
        public string Name { get; set; }

        /// <summary>声卡/音频接口名（<c>PKEY_DeviceInterface_FriendlyName</c>），如 Realtek(R) Audio。</summary>
        public string InterfaceName { get; set; }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"Id:{this.Id} Name:{this.Name} InterfaceName:{this.InterfaceName}";
        }
    }

    /// <summary>音频端点状态掩码，对应 Windows <c>DEVICE_STATE_*</c> 常量。</summary>
    [Flags]
    public enum AudioDeviceState : uint
    {
        /// <summary>设备处于活动状态（DEVICE_STATE_ACTIVE）。</summary>
        Active = 0x1,
        /// <summary>设备已禁用（DEVICE_STATE_DISABLED）。</summary>
        Disabled = 0x2,
        /// <summary>设备未出现在系统中（DEVICE_STATE_NOTPRESENT）。</summary>
        NotPresent = 0x4,
        /// <summary>设备已物理拔出（DEVICE_STATE_UNPLUGGED）。</summary>
        Unplugged = 0x8,
        /// <summary>枚举全部状态的设备（DEVICE_STATEMASK_ALL）。</summary>
        All = Active | Disabled | NotPresent | Unplugged,
    }

    /// <summary>
    /// 音频播放端点枚举工具，基于 Core Audio <c>MMDeviceEnumerator</c> COM 接口实现。
    /// </summary>
    /// <remarks>
    /// <para>线程安全：静态类无可变共享状态，<see cref="GetRenderEndpoints"/> 可并发调用；返回前已释放全部 COM 引用，
    /// 结果均为托管字符串副本。</para>
    /// <para>COM 套间要求：调用线程必须已初始化 COM（WPF UI 线程为 STA，满足要求）；
    /// 若在自建后台线程调用，需先执行 <c>CoInitializeEx</c>，否则 <c>CoCreateInstance</c> 失败并返回空列表。</para>
    /// <para>实现方式：直接按虚表槽位调用 COM 接口，避免引入额外互操作包；各槽位含义见常量注释。</para>
    /// </remarks>
    public static class AudioEndpointEnumerator
    {       
        // 虚表槽位（0..2 恒为 IUnknown：QueryInterface / AddRef / Release）
        private const int SlotEnumeratorEnumAudioEndpoints = 3;   // IMMDeviceEnumerator::EnumAudioEndpoints
        private const int SlotCollectionGetCount = 3;             // IMMDeviceCollection::GetCount
        private const int SlotCollectionItem = 4;                 // IMMDeviceCollection::Item
        private const int SlotDeviceOpenPropertyStore = 4;        // IMMDevice::OpenPropertyStore
        private const int SlotDeviceGetId = 5;                    // IMMDevice::GetId
        private const int SlotStoreGetValue = 5;                  // IPropertyStore::GetValue

        // 其它常量
        private const uint ClsctxAll = 0x17;       // CLSCTX_INPROC_SERVER | INPROC_HANDLER | LOCAL_SERVER | REMOTE_SERVER
        private const int DataFlowRender = 0;      // EDataFlow::eRender
        private const uint StorageModeRead = 0;    // STGM_READ
        private const ushort VariantTypeLpwstr = 31; // VT_LPWSTR
        private const string UnknownDeviceName = "(未知)";

        private static readonly Guid _clsidMmDeviceEnumerator = new Guid("bcde0395-e52f-467c-8e3d-c4579291692e");
        private static readonly Guid _iidImmDeviceEnumerator = new Guid("a95664d2-9614-4f35-a746-de8db63617e6");

        private static readonly PropertyKey _pkeyDeviceFriendlyName = new PropertyKey { FmtId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), PropertyId = 14 };

        private static readonly PropertyKey _pkeyDeviceInterfaceFriendlyName = new PropertyKey { FmtId = new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), PropertyId = 6 };

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAudioEndpointsDelegate(IntPtr self, int dataFlow, uint stateMask, out IntPtr collection);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetCountDelegate(IntPtr self, out uint count);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ItemDelegate(IntPtr self, uint index, out IntPtr device);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetIdDelegate(IntPtr self, out IntPtr id);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int OpenPropertyStoreDelegate(IntPtr self, uint storageMode, out IntPtr store);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetValueDelegate(IntPtr self, ref PropertyKey key, out PropVariant value);

        /// <summary>对应原生 <c>PROPERTYKEY</c> 结构（属性集 GUID + 属性 ID）。</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            /// <summary>属性集 GUID（<c>fmtid</c>）。</summary>
            public Guid FmtId;

            /// <summary>属性 ID（<c>pid</c>）。</summary>
            public uint PropertyId;
        }

        /// <summary>对应原生 <c>PROPVARIANT</c> 结构。</summary>
        /// <remarks>
        /// 仅声明读取字符串属性所需的字段：<c>vt</c>(2 字节) + 3 个保留字(6 字节) + union 前两个指针槽。
        /// x86 总长 16 字节、x64 总长 24 字节，与原生布局一致。
        /// </remarks>
        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            /// <summary>变体类型（<c>VARTYPE</c>）。</summary>
            public ushort Vt;
            /// <summary>保留字 1。</summary>
            public ushort Reserved1;
            /// <summary>保留字 2。</summary>
            public ushort Reserved2;
            /// <summary>保留字 3。</summary>
            public ushort Reserved3;
            /// <summary>union 第 1 个指针槽；<c>VT_LPWSTR</c> 时为 <c>pwszVal</c>。</summary>
            public IntPtr Pointer1;
            /// <summary>union 第 2 个指针槽（布局占位）。</summary>
            public IntPtr Pointer2;
        }

        [DllImport("ole32.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int CoCreateInstance(ref Guid clsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

        [DllImport("ole32.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int PropVariantClear(ref PropVariant pvar);

        /// <summary>判断 HRESULT 是否成功（<c>SUCCEEDED</c> 语义，hr &gt;= 0）。</summary>
        /// <param name="hr">待判断的 HRESULT。</param>
        /// <returns>成功返回 true，失败返回 false。</returns>
        private static bool Succeeded(int hr)
        {
            return hr >= 0;
        }

        /// <summary>
        /// 读取 COM 接口虚表中指定槽位的函数指针并转换为委托。
        /// </summary>
        /// <typeparam name="T">委托类型，须为 <see cref="Delegate"/> 派生类型。</typeparam>
        /// <param name="comInterface">COM 接口指针。</param>
        /// <param name="slotIndex">虚表槽位索引（0 为 QueryInterface）。</param>
        /// <returns>指向指定虚表槽位的委托。</returns>
        /// <remarks>复杂度 O(1)；每次调用分配一个委托，宜在循环外缓存。</remarks>
        private static T GetVTableMethod<T>(IntPtr comInterface, int slotIndex) where T : Delegate
        {
            var vTable = Marshal.ReadIntPtr(comInterface);
            var methodPointer = Marshal.ReadIntPtr(vTable, slotIndex * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(methodPointer);
        }

        /// <summary>
        /// 枚举系统音频渲染端点（播放设备）。
        /// </summary>
        /// <param name="state">设备状态掩码，默认仅枚举活动设备；可传入 <see cref="AudioDeviceState.All"/> 枚举全部状态。</param>
        /// <returns>按系统枚举顺序排列的端点列表；调用失败时返回空列表并输出警告日志。</returns>
        /// <remarks>
        /// <para>复杂度 O(N)，N 为设备数量；每个设备执行 1 次 GetId + 2 次属性读取。</para>
        /// <para>调用线程必须已初始化 COM 套间（见类注释）。</para>
        /// </remarks>
        public static IReadOnlyList<AudioRenderEndpoint> GetRenderEndpoints(AudioDeviceState state = AudioDeviceState.Active)
        {
            var list = new List<AudioRenderEndpoint>();
            var clsid = _clsidMmDeviceEnumerator;
            var iid = _iidImmDeviceEnumerator;

            var hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxAll, ref iid, out IntPtr enumerator);
            if (!Succeeded(hr) || enumerator == IntPtr.Zero)
            {
                Trace.TraceWarning($"{nameof(AudioEndpointEnumerator)}: CoCreateInstance(MMDeviceEnumerator) 失败，HRESULT=0x{hr:X8}");
                return list;
            }

            try
            {
                var enumAudioEndpoints = GetVTableMethod<EnumAudioEndpointsDelegate>(enumerator, SlotEnumeratorEnumAudioEndpoints);
                hr = enumAudioEndpoints(enumerator, DataFlowRender, (uint)state, out IntPtr collection);
                if (!Succeeded(hr) || collection == IntPtr.Zero)
                {
                    Trace.TraceWarning($"{nameof(AudioEndpointEnumerator)}: EnumAudioEndpoints 失败，HRESULT=0x{hr:X8}");
                    return list;
                }

                try
                {
                    var getCount = GetVTableMethod<GetCountDelegate>(collection, SlotCollectionGetCount);
                    hr = getCount(collection, out uint count);
                    if (!Succeeded(hr))
                    {
                        Trace.TraceWarning($"{nameof(AudioEndpointEnumerator)}: IMMDeviceCollection::GetCount 失败，HRESULT=0x{hr:X8}");
                        return list;
                    }

                    var item = GetVTableMethod<ItemDelegate>(collection, SlotCollectionItem);
                    for (uint i = 0; i < count; i++)
                    {
                        hr = item(collection, i, out IntPtr device);
                        if (!Succeeded(hr) || device == IntPtr.Zero) continue;                        

                        try
                        {
                            // IMMDevice::GetId 返回的 LPWSTR 由调用方用 CoTaskMemFree 释放。
                            string id = null;
                            var getId = GetVTableMethod<GetIdDelegate>(device, SlotDeviceGetId);
                            hr = getId(device, out IntPtr idPtr);
                            if (Succeeded(hr) && idPtr != IntPtr.Zero)
                            {
                                id = Marshal.PtrToStringUni(idPtr);
                                Marshal.FreeCoTaskMem(idPtr);
                            }

                            // IPropertyStore 读取 PKEY_Device_FriendlyName / PKEY_DeviceInterface_FriendlyName。
                            string name = null;
                            string interfaceName = null;
                            var openStore = GetVTableMethod<OpenPropertyStoreDelegate>(device, SlotDeviceOpenPropertyStore);
                            hr = openStore(device, StorageModeRead, out IntPtr store);
                            if (Succeeded(hr) && store != IntPtr.Zero)
                            {
                                try
                                {
                                    var getValue = GetVTableMethod<GetValueDelegate>(store, SlotStoreGetValue);
                                    name = GetString(getValue, store, _pkeyDeviceFriendlyName);
                                    interfaceName = GetString(getValue, store, _pkeyDeviceInterfaceFriendlyName);
                                }
                                finally
                                {
                                    Marshal.Release(store);
                                }
                            }

                            list.Add(new AudioRenderEndpoint
                            {
                                Id = id,
                                Name = name ?? interfaceName ?? UnknownDeviceName,
                                InterfaceName = interfaceName,
                            });
                        }
                        finally
                        {
                            Marshal.Release(device);
                        }
                    }
                }
                finally
                {
                    Marshal.Release(collection);
                }
            }
            finally
            {
                Marshal.Release(enumerator);
            }

            return list;
        }

        /// <summary>
        /// 从属性存储读取字符串属性（仅接受 <c>VT_LPWSTR</c>）。
        /// </summary>
        /// <param name="getValue">已缓存的 <c>IPropertyStore::GetValue</c> 委托。</param>
        /// <param name="store">属性存储 COM 接口指针。</param>
        /// <param name="key">属性键。</param>
        /// <returns>属性字符串；不存在、类型不符或读取失败时返回 <c>null</c>。</returns>
        private static string GetString(GetValueDelegate getValue, IntPtr store, PropertyKey key)
        {
            var hr = getValue(store, ref key, out PropVariant value);
            if (!Succeeded(hr)) return null;            

            try
            {
                if (value.Vt == VariantTypeLpwstr && value.Pointer1 != IntPtr.Zero)
                {
                    return Marshal.PtrToStringUni(value.Pointer1);
                }
                return null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
    }
}
