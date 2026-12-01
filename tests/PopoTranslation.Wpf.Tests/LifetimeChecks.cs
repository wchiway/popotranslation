using System;
using popotranslation.Services;

internal static class LifetimeChecks
{
    public static void Run()
    {
        var normal = new ApplicationLifetimeState(silentLaunch: false);
        Check(!normal.IsInitialized && !normal.IsExiting, "普通启动初始状态错误");
        Check(!normal.RequestActivation(), "托盘状态未知时不能提前显示");
        Check(normal.CompleteInitialization(trayAvailable: true), "普通首次启动应显示设置窗口");
        Check(!normal.CompleteInitialization(trayAvailable: true), "初始化只能完成一次");
        Check(normal.RequestActivation(), "就绪后普通激活应显示窗口");

        var silent = new ApplicationLifetimeState(silentLaunch: true);
        Check(!silent.CompleteInitialization(trayAvailable: true), "静默启动且托盘可用时保持隐藏");
        Check(!silent.ShouldActivateExistingInstance, "静默重复实例不得激活已有实例");

        var earlyActivation = new ApplicationLifetimeState(silentLaunch: true);
        Check(!earlyActivation.RequestActivation(), "初始化前的激活请求不得提前显示");
        Check(earlyActivation.CompleteInitialization(trayAvailable: true), "初始化后应兑现早期普通激活");

        var trayFailure = new ApplicationLifetimeState(silentLaunch: true);
        Check(trayFailure.CompleteInitialization(trayAvailable: false), "静默启动的托盘初始化失败时必须显示窗口");
        Check(trayFailure.TrayAvailable == false, "托盘失败状态未保存");
        Check(trayFailure.RequestActivation(), "无托盘时激活仍应显示窗口");

        var exiting = new ApplicationLifetimeState(silentLaunch: false);
        exiting.CompleteInitialization(trayAvailable: true);
        Check(exiting.TryBeginExit(), "首次退出应成功");
        Check(!exiting.RequestActivation(), "退出后回调不能重新打开窗口");
        Check(!exiting.TryBeginExit(), "重复退出必须幂等拒绝");
        Check(exiting.IsExiting, "退出状态未保存");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
