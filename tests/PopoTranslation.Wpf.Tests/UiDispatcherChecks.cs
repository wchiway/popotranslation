using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using popotranslation.Services;

internal static class UiDispatcherChecks
{
    public static void Run()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOnDispatcherThread(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("WPF Dispatcher 检查失败。", failure);
    }

    private static void RunOnDispatcherThread()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var adapter = new WpfUiDispatcher(dispatcher);
        Check(adapter.HasThreadAccess == dispatcher.CheckAccess() && adapter.HasThreadAccess,
            "UI 线程 HasThreadAccess 应与 Dispatcher.CheckAccess 一致");
        Check(!Task.Run(() => adapter.HasThreadAccess).GetAwaiter().GetResult(),
            "后台线程 HasThreadAccess 应为 false");

        var order = new List<int>();
        order.Add(1);
        Check(adapter.TryEnqueue(() => order.Add(3)), "UI 线程应可异步排队");
        order.Add(2);
        Check(order.Count == 2 && order[0] == 1 && order[1] == 2,
            "TryEnqueue 必须异步排队，不能在调用栈内执行");
        Pump(dispatcher);
        Check(order.Count == 3 && order[2] == 3, "UI 线程排队回调应最终执行");

        var backgroundCallbackRan = false;
        var acceptedFromBackground = Task.Run(() => adapter.TryEnqueue(() => backgroundCallbackRan = true))
            .GetAwaiter().GetResult();
        Check(acceptedFromBackground && !backgroundCallbackRan, "后台线程应能排队，回调仍须异步执行");
        Pump(dispatcher);
        Check(backgroundCallbackRan, "后台线程提交的回调应在 Dispatcher 上执行");

        var dropped = false;
        Check(adapter.TryEnqueue(() => dropped = true), "Stop 前应接受已排队回调");
        adapter.Stop();
        Check(adapter.HasThreadAccess == dispatcher.CheckAccess(), "Stop 不应改变线程访问判断");
        Check(!adapter.TryEnqueue(() => { }), "Stop 后应拒绝新回调");
        Pump(dispatcher);
        Check(!dropped, "Stop 后必须丢弃此前排队的 wrapper");

        var exceptionAdapter = new WpfUiDispatcher(dispatcher);
        var expected = new InvalidOperationException("dispatcher callback test");
        Exception? observed = null;
        dispatcher.UnhandledException += (_, args) =>
        {
            observed = args.Exception;
            args.Handled = true;
        };
        Check(exceptionAdapter.TryEnqueue(() => throw expected), "异常检查回调应可排队");
        Pump(dispatcher);
        Check(ReferenceEquals(observed, expected), "回调异常应交由 DispatcherUnhandledException 观察");
        exceptionAdapter.Stop();

        var shutdownAdapter = new WpfUiDispatcher(dispatcher);
        dispatcher.InvokeShutdown();
        Check(!shutdownAdapter.TryEnqueue(() => { }), "Dispatcher 关闭后应拒绝新回调");
    }

    private static void Pump(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
