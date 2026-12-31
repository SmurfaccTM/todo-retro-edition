using System.Runtime.InteropServices;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using WinRT;

namespace RetroTodo.App.BoardWidget;

/// <summary>What the Widgets Board calls. It calls on its own threads, so everything is passed on right away.</summary>
public sealed partial class BoardProvider(BoardService service) : IWidgetProvider
{
    // Context objects are only valid during the call, so their values are read here.
    public void CreateWidget(WidgetContext context) => Show(context);

    public void Activate(WidgetContext context) => Show(context);

    public void OnWidgetContextChanged(WidgetContextChangedArgs args) => Show(args.WidgetContext);

    public void Deactivate(string widgetId)
    {
        // Updates while nobody is looking are cheap, and the card is right as soon as the board opens.
    }

    public void DeleteWidget(string widgetId, string customState) => service.Post(() => service.Forget(widgetId));

    public void OnActionInvoked(WidgetActionInvokedArgs args)
    {
        var (id, verb, data) = (args.WidgetContext.Id, args.Verb, args.Data);
        service.Post(() => service.Do(id, verb, data));
    }

    private void Show(WidgetContext context)
    {
        var (id, size) = (context.Id, context.Size);
        service.Post(() => service.Show(id, size));
    }
}

/// <summary>Lets Windows find the provider in this process, and start the app for it when it is not running.</summary>
internal sealed partial class BoardRegistration : IDisposable
{
    public const string ClassId = "B1A5D7C4-6E0B-4B7E-9E59-2F1C0D3A7E61"; // also in AppxManifest.xml
    private const uint LocalServer = 4, MultipleUse = 1;
    private readonly uint _cookie;

    public BoardRegistration(BoardService service)
    {
        var id = new Guid(ClassId);
        Marshal.ThrowExceptionForHR(CoRegisterClassObject(in id, new Factory(new BoardProvider(service)), LocalServer, MultipleUse, out _cookie));
    }

    public void Dispose() => _ = CoRevokeClassObject(_cookie);

    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(
        in Guid classId, [MarshalAs(UnmanagedType.IUnknown)] object factory, uint context, uint flags, out uint cookie);

    [DllImport("ole32.dll")]
    private static extern int CoRevokeClassObject(uint cookie);

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(nint outer, in Guid interfaceId, out nint result);

        [PreserveSig]
        int LockServer(bool locked);
    }

    [ComVisible(true)]
    private sealed class Factory(BoardProvider provider) : IClassFactory
    {
        private const int NoAggregation = unchecked((int)0x80040110);

        public int CreateInstance(nint outer, in Guid interfaceId, out nint result)
        {
            result = 0;
            if (outer != 0) return NoAggregation;
            var instance = MarshalInspectable<IWidgetProvider>.FromManaged(provider);
            try
            {
                return Marshal.QueryInterface(instance, in interfaceId, out result);
            }
            finally
            {
                Marshal.Release(instance);
            }
        }

        public int LockServer(bool locked) => 0;
    }
}
