using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace PathGrid.Core
{
    // Windows Portable Devices (WPD): a API COM do Windows para celulares e câmeras (MTP/PTP). As interfaces são
    // declaradas à mão, com os identificadores dos cabeçalhos do SDK do Windows (PortableDeviceApi.h,
    // PortableDeviceTypes.h, PortableDevice.h). Só os métodos usados e os que vêm antes deles na tabela; a ordem é a
    // dos cabeçalhos e não pode mudar.
    static class Wpd
    {
        public static readonly Guid ClsidManager = new Guid("0af10cec-2ecd-4b92-9581-34f6ae0637f3");
        public static readonly Guid ClsidDeviceFtm = new Guid("f7c0039a-4762-488a-b4b3-760ef9a1ba9b");   // a de thread livre
        public static readonly Guid ClsidValues = new Guid("0c15d503-d017-47ce-9016-7b3f978721cc");
        public static readonly Guid ClsidKeyCollection = new Guid("de2d022d-2480-43be-97f0-d1fa2cf98f4f");
        public static readonly Guid ClsidPropVariantCollection = new Guid("08a99e2f-6d6d-4b80-af5a-baf2bcbe4cb9");

        static readonly Guid ObjectProps = new Guid("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C");
        static readonly Guid ClientProps = new Guid("204D9F0C-2292-4080-9F42-40664E70F859");
        static readonly Guid StorageProps = new Guid("01A3057A-74D6-4E80-BEA7-DC4C212CE50A");

        public static PropertyKey ObjectParentId = Key(ObjectProps, 3);
        public static PropertyKey ObjectName = Key(ObjectProps, 4);
        public static PropertyKey ObjectFormat = Key(ObjectProps, 6);
        public static PropertyKey ObjectContentType = Key(ObjectProps, 7);
        public static PropertyKey ObjectSize = Key(ObjectProps, 11);
        public static PropertyKey ObjectOriginalFileName = Key(ObjectProps, 12);
        public static PropertyKey ObjectDateCreated = Key(ObjectProps, 18);
        public static PropertyKey ObjectDateModified = Key(ObjectProps, 19);
        public static PropertyKey ObjectDateAuthored = Key(ObjectProps, 20);
        public static PropertyKey ResourceDefault = Key(new Guid("E81E79BE-34F0-41BF-B53F-F1A06AE87842"), 0);
        public static PropertyKey ClientName = Key(ClientProps, 2);
        public static PropertyKey ClientMajorVersion = Key(ClientProps, 3);
        public static PropertyKey ClientMinorVersion = Key(ClientProps, 4);
        public static PropertyKey ClientRevision = Key(ClientProps, 5);
        public static PropertyKey ClientSecurityQos = Key(ClientProps, 8);
        public static PropertyKey ClientDesiredAccess = Key(ClientProps, 9);
        public static PropertyKey StorageFreeSpace = Key(StorageProps, 5);

        public static Guid ContentFunctionalObject = new Guid("99ED0160-17FF-4C44-9D98-1D7A6F941921");
        public static Guid ContentFolder = new Guid("27E2E392-A111-48E0-AB0C-E17705A05F85");
        public static Guid ContentGenericFile = new Guid("0085E0A6-8D34-45D7-BC5C-447E59C73D48");
        public static Guid FormatPropertiesOnly = new Guid("30010000-AE6C-4804-98BA-C57B46965FE7");
        public static Guid FormatUnspecified = new Guid("30000000-AE6C-4804-98BA-C57B46965FE7");

        public const string DeviceObjectId = "DEVICE";
        public const uint SecurityImpersonation = 0x00020000, GenericRead = 0x80000000;
        public const int AccessDenied = unchecked((int)0x80070005);
        public const ushort VtDate = 7, VtLpwstr = 31;

        static PropertyKey Key(Guid fmtid, uint pid)
        {
            return new PropertyKey { Fmtid = fmtid, Pid = pid };
        }

        [DllImport("ole32.dll")]
        public static extern int PropVariantClear(ref PropVariant pv);

        public static object Create(Guid clsid)
        {
            return Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true));
        }

        // Um texto que o WPD alocou: copia e solta.
        public static string Take(IntPtr p)
        {
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        public static void Release(object com)
        {
            if (com == null) return;
            try { Marshal.ReleaseComObject(com); }
            catch (Exception) { }
        }

        public static void Check(int hr)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PropertyKey
    {
        public Guid Fmtid;
        public uint Pid;
    }

    // PROPVARIANT em 64 bits: 24 bytes, o valor a partir do 8.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public IntPtr Pointer;
        [FieldOffset(8)] public double Date;
    }

    [ComImport, Guid("a1567595-4c2f-4574-a6fa-ecef917b9a40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceManager
    {
        [PreserveSig] int GetDevices(IntPtr pnpDeviceIds, ref uint count);
        [PreserveSig] int RefreshDeviceList();
        [PreserveSig] int GetDeviceFriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr name, ref uint chars);
        [PreserveSig] int GetDeviceDescription([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr name, ref uint chars);
    }

    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDevice
    {
        [PreserveSig] int Open([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceValues clientInfo);
        [PreserveSig] int SendCommand(uint flags, IPortableDeviceValues parameters, out IPortableDeviceValues results);
        [PreserveSig] int Content(out IPortableDeviceContent content);
        [PreserveSig] int Capabilities(out IntPtr capabilities);
        [PreserveSig] int Cancel();
        [PreserveSig] int Close();
    }

    [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceContent
    {
        [PreserveSig] int EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parentId, IPortableDeviceValues filter,
            out IEnumPortableDeviceObjectIDs ids);
        [PreserveSig] int Properties(out IPortableDeviceProperties properties);
        [PreserveSig] int Transfer(out IPortableDeviceResources resources);
        [PreserveSig] int CreateObjectWithPropertiesOnly(IPortableDeviceValues values, ref IntPtr objectId);
        [PreserveSig] int CreateObjectWithPropertiesAndData(IPortableDeviceValues values, out IWpdStream data, ref uint optimalBuffer, IntPtr cookie);
        [PreserveSig] int Delete(uint options, IPortableDevicePropVariantCollection objectIds, IntPtr results);
    }

    [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceProperties
    {
        [PreserveSig] int GetSupportedProperties([MarshalAs(UnmanagedType.LPWStr)] string objectId, out IntPtr keys);
        [PreserveSig] int GetPropertyAttributes([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropertyKey key, out IntPtr attributes);
        [PreserveSig] int GetValues([MarshalAs(UnmanagedType.LPWStr)] string objectId, IPortableDeviceKeyCollection keys, out IPortableDeviceValues values);
        [PreserveSig] int SetValues([MarshalAs(UnmanagedType.LPWStr)] string objectId, IPortableDeviceValues values, out IPortableDeviceValues results);
    }

    [ComImport, Guid("fd8878ac-d841-4d17-891c-e6829cdb6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceResources
    {
        [PreserveSig] int GetSupportedResources([MarshalAs(UnmanagedType.LPWStr)] string objectId, out IntPtr keys);
        [PreserveSig] int GetResourceAttributes([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropertyKey key, out IntPtr attributes);
        [PreserveSig] int GetStream([MarshalAs(UnmanagedType.LPWStr)] string objectId, ref PropertyKey key, uint mode, ref uint optimalBuffer,
            out IWpdStream stream);
    }

    [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumPortableDeviceObjectIDs
    {
        [PreserveSig] int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] ids, ref uint fetched);
    }

    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceValues
    {
        [PreserveSig] int GetCount(ref uint count);
        [PreserveSig] int GetAt(uint index, IntPtr key, IntPtr value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetStringValue(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int GetStringValue(ref PropertyKey key, out IntPtr value);
        [PreserveSig] int SetUnsignedIntegerValue(ref PropertyKey key, uint value);
        [PreserveSig] int GetUnsignedIntegerValue(ref PropertyKey key, out uint value);
        [PreserveSig] int SetSignedIntegerValue(ref PropertyKey key, int value);
        [PreserveSig] int GetSignedIntegerValue(ref PropertyKey key, out int value);
        [PreserveSig] int SetUnsignedLargeIntegerValue(ref PropertyKey key, ulong value);
        [PreserveSig] int GetUnsignedLargeIntegerValue(ref PropertyKey key, out ulong value);
        [PreserveSig] int SetSignedLargeIntegerValue(ref PropertyKey key, long value);
        [PreserveSig] int GetSignedLargeIntegerValue(ref PropertyKey key, out long value);
        [PreserveSig] int SetFloatValue(ref PropertyKey key, float value);
        [PreserveSig] int GetFloatValue(ref PropertyKey key, out float value);
        [PreserveSig] int SetErrorValue(ref PropertyKey key, int value);
        [PreserveSig] int GetErrorValue(ref PropertyKey key, out int value);
        [PreserveSig] int SetKeyValue(ref PropertyKey key, ref PropertyKey value);
        [PreserveSig] int GetKeyValue(ref PropertyKey key, out PropertyKey value);
        [PreserveSig] int SetBoolValue(ref PropertyKey key, int value);
        [PreserveSig] int GetBoolValue(ref PropertyKey key, out int value);
        [PreserveSig] int SetIUnknownValue(ref PropertyKey key, IntPtr value);
        [PreserveSig] int GetIUnknownValue(ref PropertyKey key, out IntPtr value);
        [PreserveSig] int SetGuidValue(ref PropertyKey key, ref Guid value);
        [PreserveSig] int GetGuidValue(ref PropertyKey key, out Guid value);
    }

    [ComImport, Guid("dada2357-e0ad-492e-98db-dd61c53ba353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceKeyCollection
    {
        [PreserveSig] int GetCount(ref uint count);
        [PreserveSig] int GetAt(uint index, ref PropertyKey key);
        [PreserveSig] int Add(ref PropertyKey key);
    }

    [ComImport, Guid("89b2e422-4f1b-4316-bcef-a44afea83eb3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDevicePropVariantCollection
    {
        [PreserveSig] int GetCount(ref uint count);
        [PreserveSig] int GetAt(uint index, ref PropVariant value);
        [PreserveSig] int Add(ref PropVariant value);
    }

    // IStream, com os resultados à vista (o fim da leitura é um resultado, não uma falha).
    [ComImport, Guid("0000000c-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWpdStream
    {
        [PreserveSig] int Read([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[] buffer, int count, out int read);
        [PreserveSig] int Write([In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[] buffer, int count, out int written);
        [PreserveSig] int Seek(long move, int origin, out long position);
        [PreserveSig] int SetSize(long size);
        [PreserveSig] int CopyTo(IntPtr stream, long count, IntPtr read, IntPtr written);
        [PreserveSig] int Commit(int flags);
        [PreserveSig] int Revert();
    }

    // IPortableDeviceDataStream: IStream inteiro (11 métodos) e depois os dois dele.
    [ComImport, Guid("88e04db3-1012-4d64-9996-f703a950d3f4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceDataStream
    {
        [PreserveSig] int Read(IntPtr buffer, int count, IntPtr read);
        [PreserveSig] int Write(IntPtr buffer, int count, IntPtr written);
        [PreserveSig] int Seek(long move, int origin, IntPtr position);
        [PreserveSig] int SetSize(long size);
        [PreserveSig] int CopyTo(IntPtr stream, long count, IntPtr read, IntPtr written);
        [PreserveSig] int Commit(int flags);
        [PreserveSig] int Revert();
        [PreserveSig] int LockRegion(long offset, long count, int type);
        [PreserveSig] int UnlockRegion(long offset, long count, int type);
        [PreserveSig] int Stat(IntPtr stat, int flags);
        [PreserveSig] int Clone(out IntPtr stream);
        [PreserveSig] int GetObjectID(out IntPtr objectId);
        [PreserveSig] int Cancel();
    }

    // Os aparelhos de verdade. Todo COM roda na thread dos aparelhos (DeviceThread); quem chama espera lá fora.
    public sealed class WpdBackend : IDeviceBackend
    {
        sealed class Open
        {
            public IPortableDevice Device;
            public IPortableDeviceContent Content;
            public IPortableDeviceProperties Properties;
            public IPortableDeviceResources Resources;
        }

        readonly DeviceThread _thread = new DeviceThread();
        // Só a thread dos aparelhos mexe nestes.
        readonly Dictionary<string, Open> _open = new Dictionary<string, Open>(StringComparer.OrdinalIgnoreCase);
        IPortableDeviceManager _manager;
        IPortableDeviceKeyCollection _describeKeys, _freeKeys;

        // ---- a thread ----

        // Roda work na thread dos aparelhos. Uma falha do COM vira IOException com texto do programa; se o aparelho
        // não está mais na lista do Windows, DeviceGoneException.
        internal T Run<T>(string device, int timeoutMs, Func<bool> cancelled, Func<T> work)
        {
            return _thread.Call(delegate
            {
                try { return work(); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Exception shown = Translate(device, ex);
                    if (ReferenceEquals(shown, ex)) throw;
                    throw shown;
                }
            }, timeoutMs, cancelled);
        }

        // Sem esperar: fechar um fluxo não pode prender quem fecha atrás de um pedido parado.
        internal void Later(Action work)
        {
            _thread.Post(work);
        }

        Exception Translate(string device, Exception ex)
        {
            // A regra do aparelho que sumiu é uma só (DeviceRules.IsGone), venha a falha do COM ou já como IOException.
            bool gone = DeviceRules.IsGone(ex);
            if (ex is IOException && !gone) return ex;   // um erro do programa, já com o texto certo
            int hr = ex.HResult;
            if (device != null)
            {
                Drop(device);   // a sessão pode ter ficado inválida: o próximo pedido abre outra
                if (!gone)
                {
                    bool present = true;
                    try { present = Present(device); }
                    catch (Exception) { }
                    gone = !present;
                }
            }
            if (gone) return ex as DeviceGoneException ?? new DeviceGoneException();
            if (hr == Wpd.AccessDenied) return new IOException(DeviceRules.TextRefused);
            return new IOException("O aparelho informou um erro (0x" + hr.ToString("X8") + ").", hr);
        }

        // ---- lista de aparelhos ----

        IPortableDeviceManager Manager()
        {
            if (_manager == null) _manager = (IPortableDeviceManager)Wpd.Create(Wpd.ClsidManager);
            return _manager;
        }

        List<string> DeviceIds()
        {
            IPortableDeviceManager m = Manager();
            m.RefreshDeviceList();
            var ids = new List<string>();
            uint n = 0;
            Wpd.Check(m.GetDevices(IntPtr.Zero, ref n));
            if (n == 0) return ids;
            IntPtr array = Marshal.AllocCoTaskMem((int)n * IntPtr.Size);
            try
            {
                for (int i = 0; i < n; i++) Marshal.WriteIntPtr(array, i * IntPtr.Size, IntPtr.Zero);
                Wpd.Check(m.GetDevices(array, ref n));
                for (int i = 0; i < n; i++)
                {
                    string id = Wpd.Take(Marshal.ReadIntPtr(array, i * IntPtr.Size));
                    // disco USB (MSC) anunciado como aparelho: já está em Unidades, fica fora daqui
                    if (!string.IsNullOrEmpty(id) && !DeviceRules.IsDiskVolume(id)) ids.Add(id);
                }
            }
            finally { Marshal.FreeCoTaskMem(array); }
            return ids;
        }

        bool Present(string device)
        {
            foreach (string id in DeviceIds())
                if (string.Equals(id, device, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        delegate int NameCall(string id, IntPtr name, ref uint chars);

        static string NameOf(string id, NameCall call)
        {
            uint chars = 0;
            if (call(id, IntPtr.Zero, ref chars) < 0 || chars == 0 || chars > 4096) return null;
            IntPtr buffer = Marshal.AllocCoTaskMem(((int)chars + 1) * 2);
            try
            {
                Marshal.WriteInt16(buffer, 0, 0);
                if (call(id, buffer, ref chars) < 0) return null;
                Marshal.WriteInt16(buffer, (int)chars * 2, 0);
                string name = Marshal.PtrToStringUni(buffer);
                return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            }
            finally { Marshal.FreeCoTaskMem(buffer); }
        }

        public IList<DeviceInfo> Devices()
        {
            return Run<IList<DeviceInfo>>(null, Tuning.DeviceListTimeoutMs, null, delegate
            {
                var list = new List<DeviceInfo>();
                IPortableDeviceManager m = Manager();
                foreach (string id in DeviceIds())
                {
                    string name = NameOf(id, m.GetDeviceFriendlyName) ?? NameOf(id, m.GetDeviceDescription);
                    list.Add(new DeviceInfo { Id = id, Name = name });
                }
                // os que saíram não ficam abertos
                foreach (string was in new List<string>(_open.Keys))
                    if (!list.Exists(d => string.Equals(d.Id, was, StringComparison.OrdinalIgnoreCase))) Drop(was);
                return list;
            });
        }

        // ---- sessão com um aparelho ----

        Open Session(string device)
        {
            Open o;
            if (_open.TryGetValue(device, out o)) return o;
            var info = (IPortableDeviceValues)Wpd.Create(Wpd.ClsidValues);
            IPortableDevice dev = null;
            try
            {
                Wpd.Check(info.SetStringValue(ref Wpd.ClientName, "PathGrid"));
                Wpd.Check(info.SetUnsignedIntegerValue(ref Wpd.ClientMajorVersion, 1));
                Wpd.Check(info.SetUnsignedIntegerValue(ref Wpd.ClientMinorVersion, 0));
                Wpd.Check(info.SetUnsignedIntegerValue(ref Wpd.ClientRevision, 0));
                Wpd.Check(info.SetUnsignedIntegerValue(ref Wpd.ClientSecurityQos, Wpd.SecurityImpersonation));
                dev = (IPortableDevice)Wpd.Create(Wpd.ClsidDeviceFtm);
                int hr = dev.Open(device, info);
                if (hr == Wpd.AccessDenied)
                {
                    // o aparelho só deixa ler (iPhone): abre de novo pedindo só leitura
                    Wpd.Check(info.SetUnsignedIntegerValue(ref Wpd.ClientDesiredAccess, Wpd.GenericRead));
                    hr = dev.Open(device, info);
                }
                Wpd.Check(hr);
                o = new Open { Device = dev };
                Wpd.Check(dev.Content(out o.Content));
                Wpd.Check(o.Content.Properties(out o.Properties));
                Wpd.Check(o.Content.Transfer(out o.Resources));
                _open[device] = o;
                dev = null;
                return o;
            }
            finally
            {
                Wpd.Release(info);
                if (dev != null)
                {
                    // falhou no meio: o que já tinha sido obtido não fica para trás
                    if (o != null)
                    {
                        Wpd.Release(o.Resources);
                        Wpd.Release(o.Properties);
                        Wpd.Release(o.Content);
                    }
                    try { dev.Close(); }
                    catch (Exception) { }
                    Wpd.Release(dev);
                }
            }
        }

        void Drop(string device)
        {
            Open o;
            if (!_open.TryGetValue(device, out o)) return;
            _open.Remove(device);
            try { o.Device.Close(); }
            catch (Exception) { }
            Wpd.Release(o.Resources);
            Wpd.Release(o.Properties);
            Wpd.Release(o.Content);
            Wpd.Release(o.Device);
        }

        // ---- objetos ----

        public IList<string> ChildIds(string device, string parentId)
        {
            return Run<IList<string>>(device, Tuning.DeviceEnumTimeoutMs, null, delegate
            {
                Open o = Session(device);
                IEnumPortableDeviceObjectIDs en;
                Wpd.Check(o.Content.EnumObjects(0, parentId ?? Wpd.DeviceObjectId, null, out en));
                var ids = new List<string>();
                try
                {
                    var batch = new IntPtr[Tuning.DeviceEnumBatch];
                    for (;;)
                    {
                        uint got = 0;
                        int hr = en.Next((uint)batch.Length, batch, ref got);
                        for (int i = 0; i < got && i < batch.Length; i++)
                        {
                            string id = Wpd.Take(batch[i]);
                            batch[i] = IntPtr.Zero;
                            if (!string.IsNullOrEmpty(id)) ids.Add(id);
                        }
                        Wpd.Check(hr);
                        if (hr != 0 || got == 0) break;   // S_FALSE: acabou
                    }
                }
                finally { Wpd.Release(en); }
                return ids;
            });
        }

        IPortableDeviceKeyCollection Keys(params PropertyKey[] keys)
        {
            var c = (IPortableDeviceKeyCollection)Wpd.Create(Wpd.ClsidKeyCollection);
            for (int i = 0; i < keys.Length; i++) Wpd.Check(c.Add(ref keys[i]));
            return c;
        }

        static string Text(IPortableDeviceValues v, ref PropertyKey key)
        {
            IntPtr p;
            if (v.GetStringValue(ref key, out p) < 0) return null;
            string s = Wpd.Take(p);
            return string.IsNullOrEmpty(s) ? null : s;
        }

        // As datas do aparelho vêm sem fuso: valem como hora local.
        static DateTime Date(IPortableDeviceValues v, ref PropertyKey key)
        {
            PropVariant pv;
            if (v.GetValue(ref key, out pv) < 0) return default(DateTime);
            try
            {
                if (pv.Vt != Wpd.VtDate) return default(DateTime);
                return DateTime.SpecifyKind(DateTime.FromOADate(pv.Date), DateTimeKind.Local).ToUniversalTime();
            }
            catch (Exception) { return default(DateTime); }
            finally { Wpd.PropVariantClear(ref pv); }
        }

        public DeviceObject Describe(string device, string objectId)
        {
            return Run(device, Tuning.DeviceCallTimeoutMs, null, delegate
            {
                Open o = Session(device);
                if (_describeKeys == null)
                    _describeKeys = Keys(Wpd.ObjectName, Wpd.ObjectOriginalFileName, Wpd.ObjectContentType, Wpd.ObjectSize,
                        Wpd.ObjectDateModified, Wpd.ObjectDateCreated, Wpd.ObjectDateAuthored);
                IPortableDeviceValues v;
                int got = o.Properties.GetValues(objectId, _describeKeys, out v);
                if (got < 0 && DeviceRules.IsNotFound(Marshal.GetExceptionForHR(got))) return null;   // o objeto não existe mais
                Wpd.Check(got);
                try
                {
                    var d = new DeviceObject { Id = objectId };
                    d.Name = Text(v, ref Wpd.ObjectOriginalFileName) ?? Text(v, ref Wpd.ObjectName) ?? objectId;
                    Guid type;
                    if (v.GetGuidValue(ref Wpd.ObjectContentType, out type) >= 0)
                        d.IsDir = type == Wpd.ContentFolder || type == Wpd.ContentFunctionalObject;
                    ulong size;
                    if (!d.IsDir && v.GetUnsignedLargeIntegerValue(ref Wpd.ObjectSize, out size) >= 0)
                        d.Size = size > long.MaxValue ? 0 : (long)size;
                    d.CreatedUtc = Date(v, ref Wpd.ObjectDateCreated);
                    d.ModifiedUtc = Date(v, ref Wpd.ObjectDateModified);
                    if (d.ModifiedUtc == default(DateTime)) d.ModifiedUtc = d.CreatedUtc;
                    if (d.ModifiedUtc == default(DateTime)) d.ModifiedUtc = Date(v, ref Wpd.ObjectDateAuthored);
                    if (d.CreatedUtc == default(DateTime)) d.CreatedUtc = d.ModifiedUtc;
                    return d;
                }
                finally { Wpd.Release(v); }
            });
        }

        public long FreeSpace(string device, string storageId)
        {
            if (storageId == null) return -1;
            return Run(device, Tuning.DeviceCallTimeoutMs, null, delegate
            {
                Open o = Session(device);
                if (_freeKeys == null) _freeKeys = Keys(Wpd.StorageFreeSpace);
                IPortableDeviceValues v;
                if (o.Properties.GetValues(storageId, _freeKeys, out v) < 0 || v == null) return -1L;
                try
                {
                    ulong free;
                    return v.GetUnsignedLargeIntegerValue(ref Wpd.StorageFreeSpace, out free) >= 0 && free <= long.MaxValue ? (long)free : -1L;
                }
                finally { Wpd.Release(v); }
            });
        }

        // ---- ler ----

        static int Chunk(uint suggested)
        {
            if (suggested == 0) return Tuning.DeviceReadChunk;
            return (int)Math.Max(64 * 1024, Math.Min(suggested, (uint)Tuning.DeviceChunkMax));
        }

        public IDeviceStream OpenRead(string device, string objectId)
        {
            return Run<IDeviceStream>(device, Tuning.DeviceCallTimeoutMs, null, delegate
            {
                Open o = Session(device);
                uint optimal = 0;
                IWpdStream s;
                Wpd.Check(o.Resources.GetStream(objectId, ref Wpd.ResourceDefault, 0 /* STGM_READ */, ref optimal, out s));
                return new ReadStream(this, device, s, Chunk(optimal));
            });
        }

        // Cada pedido lê para a memória do próprio fluxo, na thread dos aparelhos, e só depois de ele voltar os bytes
        // vão para o bloco de quem pediu: um pedido abandonado nunca escreve num bloco que já voltou para o estoque.
        sealed class ReadStream : IDeviceStream
        {
            readonly WpdBackend _owner;
            readonly string _device;
            IWpdStream _stream;
            byte[] _buffer;
            volatile bool _cancelled;
            int _closed;

            public ReadStream(WpdBackend owner, string device, IWpdStream stream, int chunk)
            {
                _owner = owner;
                _device = device;
                _stream = stream;
                _buffer = new byte[chunk];
            }

            public int Read(IntPtr buffer, int count)
            {
                if (_cancelled) throw new OperationCanceledException();
                byte[] mine = _buffer;
                IWpdStream s = _stream;
                if (mine == null || s == null) throw new IOException(DeviceRules.TextNoAnswer);
                int want = Math.Min(count, mine.Length);
                int n;
                try
                {
                    n = _owner.Run(_device, Tuning.DeviceCallTimeoutMs, () => _cancelled, delegate
                    {
                        int got;
                        Wpd.Check(s.Read(mine, want, out got));
                        return got;
                    });
                }
                catch
                {
                    _buffer = null;   // o pedido pode ainda estar escrevendo nela: nunca mais é usada
                    throw;
                }
                if (n > 0) Marshal.Copy(mine, 0, buffer, n);
                return n;
            }

            public void Cancel() { _cancelled = true; }

            public void Dispose()
            {
                if (System.Threading.Interlocked.Exchange(ref _closed, 1) != 0) return;
                IWpdStream s = _stream;
                _stream = null;
                _owner.Later(delegate { Wpd.Release(s); });
            }
        }

        // ---- criar ----

        IPortableDeviceValues NewObject(string parentId, string name, Guid contentType, Guid format)
        {
            var v = (IPortableDeviceValues)Wpd.Create(Wpd.ClsidValues);
            try
            {
                Wpd.Check(v.SetStringValue(ref Wpd.ObjectParentId, parentId));
                Wpd.Check(v.SetStringValue(ref Wpd.ObjectName, name));
                Wpd.Check(v.SetStringValue(ref Wpd.ObjectOriginalFileName, name));
                Wpd.Check(v.SetGuidValue(ref Wpd.ObjectContentType, ref contentType));
                Wpd.Check(v.SetGuidValue(ref Wpd.ObjectFormat, ref format));
                return v;
            }
            catch
            {
                Wpd.Release(v);   // um Set falhou: a coleção não fica para trás
                throw;
            }
        }

        public string CreateFolder(string device, string parentId, string name)
        {
            if (parentId == null) throw new IOException(DeviceRules.TextNoFolderHere);
            return Run(device, Tuning.DeviceCallTimeoutMs, null, delegate
            {
                Open o = Session(device);
                IPortableDeviceValues v = NewObject(parentId, name, Wpd.ContentFolder, Wpd.FormatPropertiesOnly);
                try
                {
                    IntPtr id = IntPtr.Zero;
                    Wpd.Check(o.Content.CreateObjectWithPropertiesOnly(v, ref id));
                    return Wpd.Take(id);
                }
                finally { Wpd.Release(v); }
            });
        }

        public IDeviceSink Create(string device, string parentId, string name, long size)
        {
            if (parentId == null) throw new IOException(DeviceRules.TextNotHere);
            return Run<IDeviceSink>(device, Tuning.DeviceCallTimeoutMs, null, delegate
            {
                Open o = Session(device);
                IPortableDeviceValues v = NewObject(parentId, name, Wpd.ContentGenericFile, Wpd.FormatUnspecified);
                try
                {
                    Wpd.Check(v.SetUnsignedLargeIntegerValue(ref Wpd.ObjectSize, (ulong)Math.Max(0, size)));
                    uint optimal = 0;
                    IWpdStream s;
                    Wpd.Check(o.Content.CreateObjectWithPropertiesAndData(v, out s, ref optimal, IntPtr.Zero));
                    return new Sink(this, device, s, Chunk(optimal));
                }
                finally { Wpd.Release(v); }
            });
        }

        sealed class Sink : IDeviceSink
        {
            readonly WpdBackend _owner;
            readonly string _device;
            IWpdStream _stream;
            byte[] _buffer;
            int _closed;
            volatile bool _committed;

            public Sink(WpdBackend owner, string device, IWpdStream stream, int chunk)
            {
                _owner = owner;
                _device = device;
                _stream = stream;
                _buffer = new byte[chunk];
            }

            public void Write(IntPtr buffer, int count)
            {
                int done = 0;
                while (done < count)
                {
                    byte[] mine = _buffer;
                    IWpdStream s = _stream;
                    if (mine == null || s == null) throw new IOException(DeviceRules.TextNoAnswer);
                    int n = Math.Min(count - done, mine.Length);
                    Marshal.Copy(buffer + done, mine, 0, n);
                    try
                    {
                        _owner.Run(_device, Tuning.DeviceCallTimeoutMs, null, delegate
                        {
                            int sent = 0;
                            while (sent < n)
                            {
                                int wrote;
                                byte[] part = mine;
                                if (sent > 0)
                                {
                                    part = new byte[n - sent];
                                    Buffer.BlockCopy(mine, sent, part, 0, n - sent);
                                }
                                Wpd.Check(s.Write(part, n - sent, out wrote));
                                if (wrote <= 0) throw new IOException("O aparelho parou de aceitar dados.");
                                sent += wrote;
                            }
                            return 0;
                        });
                    }
                    catch
                    {
                        _buffer = null;   // o pedido pode ainda estar lendo dela
                        throw;
                    }
                    done += n;
                }
            }

            public string Commit()
            {
                IWpdStream s = _stream;
                if (s == null) throw new IOException(DeviceRules.TextNoAnswer);
                string id = _owner.Run(_device, Tuning.DeviceCallTimeoutMs, null, delegate
                {
                    Wpd.Check(s.Commit(0));
                    _committed = true;
                    string made = null;
                    try
                    {
                        var data = s as IPortableDeviceDataStream;
                        IntPtr p;
                        if (data != null && data.GetObjectID(out p) >= 0) made = Wpd.Take(p);
                    }
                    catch (Exception) { }   // sem o identificador, a pasta é lida de novo quando for preciso
                    return made;
                });
                Dispose();
                return id;
            }

            public void Abort() { Dispose(); }

            // Sem Commit, o que foi enviado é desfeito (Revert) antes de o fluxo ser solto, na thread dos aparelhos:
            // vale para Abort, para o descarte comum e para o que a DeviceThread faz num pedido abandonado pelo prazo.
            public void Dispose()
            {
                if (System.Threading.Interlocked.Exchange(ref _closed, 1) != 0) return;
                IWpdStream s = _stream;
                _stream = null;
                if (s == null) return;
                _owner.Later(delegate
                {
                    if (!_committed)
                        try { s.Revert(); }
                        catch (Exception) { }
                    Wpd.Release(s);
                });
            }
        }

        // ---- renomear ----

        public void Rename(string device, string objectId, string newName)
        {
            if (objectId == null) throw new IOException(DeviceRules.TextNoRenameHere);
            Run(device, Tuning.DeviceCallTimeoutMs, null, delegate
            {
                Open o = Session(device);
                var v = (IPortableDeviceValues)Wpd.Create(Wpd.ClsidValues);
                IPortableDeviceValues results = null;
                try
                {
                    Wpd.Check(v.SetStringValue(ref Wpd.ObjectOriginalFileName, newName));
                    int hr = o.Properties.SetValues(objectId, v, out results);
                    Wpd.Check(hr);
                    if (hr != 0) throw new IOException(DeviceRules.TextRefused);   // S_FALSE: o aparelho não aceitou o nome
                    return 0;
                }
                finally
                {
                    Wpd.Release(results);
                    Wpd.Release(v);
                }
            });
        }

        // ---- apagar ----

        public void Delete(string device, string objectId)
        {
            if (objectId == null) throw new IOException(DeviceRules.TextStorageStays);
            Run(device, Tuning.DeviceCallTimeoutMs, null, delegate
            {
                Open o = Session(device);
                var ids = (IPortableDevicePropVariantCollection)Wpd.Create(Wpd.ClsidPropVariantCollection);
                var pv = new PropVariant { Vt = Wpd.VtLpwstr, Pointer = Marshal.StringToCoTaskMemUni(objectId) };
                try
                {
                    Wpd.Check(ids.Add(ref pv));
                    int hr = o.Content.Delete(0 /* sem recursão */, ids, IntPtr.Zero);
                    Wpd.Check(hr);
                    if (hr != 0) throw new IOException(DeviceRules.TextRefused);   // S_FALSE: o aparelho não apagou
                    return 0;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pv.Pointer);
                    Wpd.Release(ids);
                }
            });
        }
    }
}
