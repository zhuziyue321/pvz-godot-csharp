using Godot;

namespace Pvz.Mods.Chat;

/// <summary>
/// 模组「聊天」：屏幕最下方一条半透明输入框，按聊天键打字、回车发送。
///
/// 移植自 `../pvz-dream-refactor/mods/chat/main.gd`（源：`../Dream/mods_builtin/chat/`）。
/// 原版《植物大战僵尸》没有聊天，这是同人加的，所以整条链路都在这个目录里，
/// 本体只认 `ModLoader`（发现 / 安装 / 卸载）。
///
/// 装了两颗节点（都挂在本模组名下，所以**跨场景常驻**：主菜单 / 关卡 / 选卡都能收发）：
///   1. `ChatService`（`ChatService.cs`）—— 消息历史 + 收发 + 对端名字登记。
///      别的模组要播一条黄色系统消息就调它的 `send_system(text)`。
///   2. `ChatBox`（`ChatBox.cs`）—— 屏幕最下方那一条半透明输入框 + 最近几条消息。
///
/// ★ 为什么挂在 `ModLoader` 下：本工程没有 Dream 的 `Global` autoload，而 `ModLoader`
///   是模组系统唯一的常驻 Node —— 挂在它下面，`unload_all()` 时两颗节点跟着本模组
///   一起释放，不留下无主节点。节点路径是 `/root/ModLoader/ChatService`（别的模组按这个取）。
///
/// ★ 快捷键：动作 `chat.open`，默认 **T**，在设置面板「快捷键」页里改（`KeyBindings` 统一管）。
///   关掉模组 = 两颗节点一起释放、屏幕上一行不剩；动作本身留在 `KeyBindings` 里
///   （`KeyBindings` 没有撤销接口，留着也不会有监听方，重启后随模组一起消失）。
///
/// 关联：ChatService.cs ｜ ChatBox.cs ｜ `docs/模块/聊天与指令.md`
/// </summary>
public partial class Main : ModBase
{
    /// <summary>
    /// 两颗节点挂在 `ModLoader` 下的名字（`ChatService` 也是**别的模组取它的路径**：
    /// `ModLoader.get_node_or_null("ChatService")`，改名要同步改指令模组与文档）
    /// </summary>
    public const string SERVICE_NODE_NAME = "ChatService";
    public const string BOX_NODE_NAME = "ChatBox";
    /// <summary>打字键的动作名与默认键（物理键位 T）</summary>
    public static readonly StringName OPEN_ACTION = "chat.open";
    public const Key OPEN_KEY = Key.T;
    /// <summary>设置面板「快捷键」页里那一行的显示名</summary>
    public const string OPEN_ACTION_NAME = "聊天";

    private ChatService _service;
    private ChatBox _box;

    public override void on_load()
    {
        _ensure_service();
        _ensure_box();
        _register_shortcut();
        set_settings_builder(Callable.From<SettingsPage>(_build_settings));
        Log.Info($"[{id}] 聊天就绪（打开键 {KeyBindings.Instance.action_text(OPEN_ACTION)}；"
            + $"服务节点 {ModLoader.Instance.Name}/{SERVICE_NODE_NAME}）");
    }

    public override void on_unload()
    {
        if (_box != null && GodotObject.IsInstanceValid(_box))
        {
            _box.QueueFree();
        }
        _box = null;
        if (_service != null && GodotObject.IsInstanceValid(_service))
        {
            _service.QueueFree();
        }
        _service = null;
    }

    /// <summary>模组详情里的「设置」一段：怎么用 + 当前这个键是什么</summary>
    private void _build_settings(SettingsPage page)
    {
        page.add_hint("按「聊天键」（默认 T）展开屏幕最下方那条半透明输入框，打字后回车发送、Esc 取消；"
            + "最近几条消息显示在输入框上方，一段时间没有新消息自动隐藏。");
        page.add_hint("消息前面是发信人的名字：`<名字> 内容`；系统消息没有名字，整行黄色。");
        page.add_hint($"当前聊天键：{KeyBindings.Instance.action_text(OPEN_ACTION)}（在「快捷键」页改，动作名「聊天」）。");
        page.add_hint("别的模组要播系统消息："
            + "`ModLoader.get_node_or_null(\"ChatService\").send_system(\"文本\")`。");
    }

    //region 安装

    private void _ensure_service()
    {
        if (_service != null && GodotObject.IsInstanceValid(_service))
        {
            return;
        }
        var existing = ModLoader.Instance.GetNodeOrNull(SERVICE_NODE_NAME);
        if (existing != null)
        {
            _service = existing as ChatService;
            if (_service == null)
            {
                Log.Error($"[{id}] {SERVICE_NODE_NAME} 节点不是 ChatService，聊天服务不可用");
            }
            return;
        }
        _service = new ChatService { Name = SERVICE_NODE_NAME };
        ModLoader.Instance.AddChild(_service);
    }

    private void _ensure_box()
    {
        if (_box != null && GodotObject.IsInstanceValid(_box))
        {
            return;
        }
        var existing = ModLoader.Instance.GetNodeOrNull(BOX_NODE_NAME);
        if (existing != null)
        {
            _box = existing as ChatBox;
            return;
        }
        _box = new ChatBox { Name = BOX_NODE_NAME };
        _box.setup(_service);
        ModLoader.Instance.AddChild(_box);
    }

    /// <summary>
    /// 把打字键登记进 `KeyBindings`（不写死键：玩家在设置面板里改，本模组只认动作名）
    ///
    /// 重复注册（例如热重载）只会告警、不会覆盖已改过的键位。
    /// </summary>
    private void _register_shortcut()
    {
        var bindings = KeyBindings.Instance;
        if (!bindings.has_action(OPEN_ACTION))
        {
            bindings.register_action(OPEN_ACTION, OPEN_ACTION_NAME, (int)OPEN_KEY);
        }
    }

    //endregion
}
