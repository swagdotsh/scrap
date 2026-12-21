using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Scrap;

public static class ShareSheet
{
    private static readonly Guid ManagerId = new("a5caee9b-8708-49d1-8d36-67d25a8da00c");
    private static readonly Dictionary<nint, DataTransferManager> managers = [];
    private static readonly Dictionary<nint, (Uri Url, string Title, string Description)> shared = [];
    // Kept here so the handlers live as long as their window's share manager.
    private static readonly List<TypedEventHandler<DataTransferManager, DataRequestedEventArgs>> handlers = [];
    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        nint GetForWindow(nint appWindow, ref Guid riid);
        void ShowShareUIForWindow(nint appWindow);
    }

    /// Opens Windows' share sheet for `url`. Each window has its own share manager.
    public static void Show(nint window, Uri url, string title, string description = "last.fm track")
    {
        var interop = DataTransferManager.As<IDataTransferManagerInterop>();
        if (!managers.TryGetValue(window, out var manager))
        {
            var managerId = ManagerId;
            var pointer = interop.GetForWindow(window, ref managerId);
            manager = WinRT.MarshalInterface<DataTransferManager>.FromAbi(pointer);
            TypedEventHandler<DataTransferManager, DataRequestedEventArgs> handler = (_, args) => OnDataRequested(window, args);
            handlers.Add(handler);
            manager.DataRequested += handler;
            managers[window] = manager;
        }
        shared[window] = (url, title, description);
        interop.ShowShareUIForWindow(window);
    }

    private static void OnDataRequested(nint window, DataRequestedEventArgs args)
    {
        if (!shared.TryGetValue(window, out var item)) return;
        args.Request.Data.Properties.Title = string.IsNullOrWhiteSpace(item.Title) ? "Share" : item.Title;
        args.Request.Data.Properties.Description = item.Description;
        args.Request.Data.SetWebLink(item.Url);
    }
}
