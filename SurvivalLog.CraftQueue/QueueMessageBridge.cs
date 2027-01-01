using System;
using System.Collections.Generic;
using HarmonyLib;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// JS → C# 主动通知桥（Harmony Prefix on BaseWebView.HandleMessageEmitted）：
/// 工作台队列脚本经 window.vuplex.postMessage('__CQ__:' + payload) 主动上报就绪、可见态与命令，
/// 消除 0.5s ui()/drain() 回调轮询；安装失败时自动降级回原有轮询兜底。
/// </summary>
internal static class QueueMessageBridge
{
    private const string PrefixTag = "__CQ__:";
    private static bool _attempted;
    private static readonly HashSet<string> Warned = new();

    internal static bool Installed { get; private set; }

    internal static void Install()
    {
        if (_attempted) return;
        _attempted = true;
        try
        {
            var target = AccessTools.Method(
                typeof(Vuplex.WebView.Internal.BaseWebView),
                "HandleMessageEmitted",
                new[] { typeof(string) });
            if (target == null)
            {
                CraftQueuePlugin.Log?.LogWarning("[CraftQueue] HandleMessageEmitted 缺失，队列桥降级回轮询通道");
                return;
            }

            var h = new Harmony(CraftQueuePlugin.Guid + ".bridge");
            h.Patch(target, prefix: new HarmonyMethod(typeof(QueueMessageBridge), nameof(HandleMessagePrefix)));
            Installed = true;
            CraftQueuePlugin.Log?.LogInfo("[CraftQueue] 主动通知桥已挂（HandleMessageEmitted）：状态与命令改走 vuplex.postMessage，轮询清零");
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log?.LogWarning("[CraftQueue] 主动通知桥安装异常（降级回轮询通道）: " + e.Message);
        }
    }

    private static bool HandleMessagePrefix(string __0)
    {
        if (string.IsNullOrEmpty(__0)) return true;
        bool own = __0.StartsWith(PrefixTag, StringComparison.Ordinal);
        try
        {
            if (!own)
            {
                if (__0.Length >= 2 && __0[0] == '1' && __0[1] == '\x1E')
                    QueueUi.EnqueueBridgeMessage("reload");
                return true;
            }

            QueueUi.EnqueueBridgeMessage(__0.Substring(PrefixTag.Length));
            return false;
        }
        catch (Exception e)
        {
            if (Warned.Add("prefix"))
                CraftQueuePlugin.Log?.LogWarning("[CraftQueue] 主动通知桥处理异常: " + e.Message);
            return !own;
        }
    }
}
