using Godot;
using GodotArray = Godot.Collections.Array;
using GodotDictionary = Godot.Collections.Dictionary;
using Godot.Collections;
using System;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 用户系统（autoload: UserManager）
///
/// 精简移植自原版 `Lawn/System/ProfileMgr.cpp` + `PlayerInfo.cpp`：
/// 管理「用户索引 + 当前用户 + 每个用户的基础档」：
///   · 索引 `user://users.json`：只留 id / 名字 / next_id / current（建删改查列表用）；
///   · 个人档 `user://users/&lt;id&gt;/profile.json`：完整 `PlayerProfile`（进度 / 金币 / 解锁…）；
///   · 同目录下还有 `adventure.json`（`AdventureSave` 的明细）。
/// 旧版 v1 的 users.json 把整份档写在索引里，启动时自动拆到个人档并重写索引。
///
/// 与原版的差异：
///   · 原版把「用户摘要」写 `userdata/users.dat`、每个用户的详细档写 `userdata/user&lt;id&gt;.dat`；
///     这里索引与个人档都是 JSON，目录固定 `user://users/&lt;id&gt;/`，改名不搬目录。
///   · 原版启动时没有用户就弹「NEW USER」创建框（见 LawnApp::FinishCreateUserDialog 的调用链）；
///     这里不在 autoload 里静默造默认档，由主菜单判断 `get_current_profile() == null` 后
///     打开创建面板 —— 和原版「没有档案就先建一个」的流程一致。
///   · 原版最多 200 个档案、UserDialog 只在少于 8 个时显示「建立新用户」；
///     这里直接限制 8 个，避免列表 / 存档目录无限增长。
///
/// 业务侧只认这里：取当前档 `get_current_profile()`，切用户 `switch_user()`，
/// 加 / 改名 / 删 `add_user()` / `rename_user()` / `delete_user()`。
/// 改完档里的数值后调 `save_users()` 落盘（索引 + 每份个人档一起写）。
///
/// 移植自 `src/core/autoload/user_manager.gd`（源版 `class_name UserManagerClass`
/// 是为了避开 autoload 同名；C# 侧类名对齐 autoload 名，外部统一写 `UserManager.Instance.xxx()`）。
/// </summary>
public partial class UserManager : Node
{
    /// <summary>用户列表或当前用户发生变化（列表重建用）</summary>
    [Signal]
    public delegate void UsersChangedEventHandler();

    /// <summary>当前用户切换 / 被改名 / 被删除后发出；空串 = 当前没有用户</summary>
    [Signal]
    public delegate void CurrentUserChangedEventHandler(string user_name);

    public const string USERS_PATH = "user://users.json";
    /// <summary>索引版本：v1 = 整份档写在 users.json（读时迁移）；v2 = 索引只留摘要</summary>
    public const int USERS_VERSION = 2;
    /// <summary>个人档版本：读到更高版本时该文件进入只读（避免旧程序写坏新档）</summary>
    public const int PROFILE_VERSION = 1;
    /// <summary>个人档文件名（放在 user://users/&lt;id&gt;/ 下）</summary>
    public const string PROFILE_FILE_NAME = "profile.json";
    /// <summary>每个用户一个目录：个人档与后续关卡存档 / 配置放这里</summary>
    public const string USERS_DIR = "user://users";
    /// <summary>与 UserDialog 的口径一致：最多 8 个用户（原版列表里 mNumUsers &lt; 8 才显示「建立新用户」）</summary>
    public const int MAX_USERS = 8;
    /// <summary>原版 NewUserDialog 的 mMaxChars</summary>
    public const int MAX_NAME_LENGTH = 12;
    /// <summary>读到更高版本档时的统一错误文案</summary>
    public const string READ_ONLY_ERROR = "用户存档版本过高，当前为只读模式";

    /// <summary>当前实例（autoload 注入）</summary>
    public static UserManager Instance { get; private set; }

    /// <summary>用户列表（按创建顺序；列表显示时当前用户排第一）</summary>
    private readonly List<PlayerProfile> _profiles = new();
    private string _current_name = "";
    /// <summary>下一个用户 id（用户目录名用；用户改名不影响目录）</summary>
    private int _next_id = 1;
    /// <summary>索引版本过高时进入只读，禁止覆盖别人的新档</summary>
    private bool _read_only = false;
    /// <summary>个人档版本过高 / 损坏的 id：这些档不写回（索引仍可写）</summary>
    private readonly HashSet<int> _read_only_profile_ids = new();

    public override void _EnterTree()
    {
        Instance = this;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public override void _Ready()
    {
        load_users();
    }

    //region 查询

    public int get_user_count()
    {
        return _profiles.Count;
    }

    public Godot.Collections.Array<string> get_user_names()
    {
        var names = new Godot.Collections.Array<string>();
        foreach (var profile in _profiles)
        {
            names.Add(profile.name);
        }
        return names;
    }

    /// <summary>全部用户档（浅拷贝数组，元素本身仍是同一个对象；只读遍历用）</summary>
    public Godot.Collections.Array<PlayerProfile> get_profiles()
    {
        var copy = new Godot.Collections.Array<PlayerProfile>();
        foreach (var profile in _profiles)
        {
            copy.Add(profile);
        }
        return copy;
    }

    public string get_current_user_name()
    {
        return _current_name;
    }

    /// <summary>当前用户档；没有用户时返回 null（主菜单据此弹创建面板）</summary>
    public PlayerProfile get_current_profile()
    {
        var index = _find_index(_current_name);
        return index >= 0 ? _profiles[index] : null;
    }

    /// <summary>按名字取用户档（不区分大小写，与原版 `StringLessNoCase` 的 ProfileMap 一致）</summary>
    public PlayerProfile get_profile(string user_name)
    {
        var index = _find_index(user_name);
        return index >= 0 ? _profiles[index] : null;
    }

    /// <summary>
    /// 档内字段被原地改写（如调试页的创造模式开关）后调它：复用 `current_user_changed`
    /// 让主菜单等界面按新档重刷。当前用户不变，只是通知「数据变了」。
    /// </summary>
    public void notify_profile_changed()
    {
        EmitSignal(SignalName.CurrentUserChanged, _current_name);
        CoreEvents.emit(CoreEvents.USER_PROFILE_CHANGED, new GodotDictionary
        {
            { (Variant)"name", (Variant)_current_name },
        });
    }

    /// <summary>
    /// 当前用户的存档目录；没有用户时返回空串。后续关卡存档写这里，不要直接拼用户名
    /// （用户名只用于显示，目录名用 id，改名不会挪目录）。
    /// </summary>
    public string get_current_user_dir()
    {
        var profile = get_current_profile();
        return profile != null ? get_user_dir(profile) : "";
    }

    public string get_user_dir(PlayerProfile profile)
    {
        return $"{USERS_DIR}/{profile.id}";
    }

    /// <summary>去掉首尾空白、把换行 / 制表符折成空格、合并连续空格（原版 `NewUserDialog::GetName`）</summary>
    public string normalize_name(string raw_name)
    {
        var text = (raw_name ?? "").StripEdges();
        text = text.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
        while (text.Contains("  "))
        {
            text = text.Replace("  ", " ");
        }
        return text;
    }
    //endregion

    //region 增删改 / 切换

    /// <summary>新建用户；成功返回空串，失败返回给界面显示的中文原因</summary>
    public string add_user(string raw_name)
    {
        if (_read_only)
        {
            return READ_ONLY_ERROR;
        }
        var user_name = normalize_name(raw_name);
        if (string.IsNullOrEmpty(user_name))
        {
            return "用户名不能为空";
        }
        if (user_name.Length > MAX_NAME_LENGTH)
        {
            return $"用户名最多 {MAX_NAME_LENGTH} 个字符";
        }
        if (_profiles.Count >= MAX_USERS)
        {
            return $"最多只能创建 {MAX_USERS} 个用户";
        }
        if (_find_index(user_name) >= 0)
        {
            return "该用户名已存在";
        }

        var profile = new PlayerProfile();
        profile.id = _next_id;
        _next_id += 1;
        profile.name = user_name;
        _profiles.Add(profile);
        _ensure_user_dir(profile);

        // 没有任何用户时，新建的这个直接成为当前用户（首次启动建档后主菜单就能读到名字）
        var became_current = string.IsNullOrEmpty(_current_name);
        if (became_current)
        {
            _current_name = user_name;
        }
        save_users();
        EmitSignal(SignalName.UsersChanged);
        CoreEvents.emit(CoreEvents.USER_CREATED, new GodotDictionary
        {
            { (Variant)"name", (Variant)user_name },
            { (Variant)"id", (Variant)profile.id },
        });
        CoreEvents.emit(CoreEvents.USER_LIST_CHANGED, new GodotDictionary());
        if (became_current)
        {
            EmitSignal(SignalName.CurrentUserChanged, _current_name);
            CoreEvents.emit(CoreEvents.USER_SWITCHED, new GodotDictionary
            {
                { (Variant)"name", (Variant)_current_name },
                { (Variant)"previous", (Variant)"" },
            });
        }
        Log.Info($"用户系统：新建用户「{user_name}」（id={profile.id}）");
        return "";
    }

    /// <summary>重命名用户；成功返回空串，失败返回原因</summary>
    public string rename_user(string old_name, string new_name)
    {
        if (_read_only)
        {
            return READ_ONLY_ERROR;
        }
        var old_key = normalize_name(old_name);
        var new_key = normalize_name(new_name);
        if (string.IsNullOrEmpty(new_key))
        {
            return "新用户名不能为空";
        }
        if (new_key.Length > MAX_NAME_LENGTH)
        {
            return $"新用户名最多 {MAX_NAME_LENGTH} 个字符";
        }

        var index = _find_index(old_key);
        if (index < 0)
        {
            return "原用户不存在";
        }
        if (old_key == new_key)
        {
            return "新用户名不能与原用户名相同";
        }
        var duplicate = _find_index(new_key);
        if (duplicate >= 0 && duplicate != index)
        {
            return "新用户名已存在";
        }

        var profile = _profiles[index];
        var was_current = profile.name == _current_name;
        profile.name = new_key;
        if (was_current)
        {
            _current_name = new_key;
        }
        save_users();
        EmitSignal(SignalName.UsersChanged);
        CoreEvents.emit(CoreEvents.USER_RENAMED, new GodotDictionary
        {
            { (Variant)"old_name", (Variant)old_key },
            { (Variant)"new_name", (Variant)new_key },
        });
        CoreEvents.emit(CoreEvents.USER_LIST_CHANGED, new GodotDictionary());
        if (was_current)
        {
            EmitSignal(SignalName.CurrentUserChanged, _current_name);
            CoreEvents.emit(CoreEvents.USER_SWITCHED, new GodotDictionary
            {
                { (Variant)"name", (Variant)new_key },
                { (Variant)"previous", (Variant)old_key },
            });
        }
        Log.Info($"用户系统：用户「{old_key}」改名为「{new_key}」");
        return "";
    }

    /// <summary>
    /// 删除用户；成功返回空串，失败返回原因。
    /// 删的是当前用户时自动切到列表里的第一个；删光后当前用户为空（界面负责再弹创建）。
    /// </summary>
    public string delete_user(string user_name)
    {
        if (_read_only)
        {
            return READ_ONLY_ERROR;
        }
        var index = _find_index(normalize_name(user_name));
        if (index < 0)
        {
            return "用户不存在";
        }

        var profile = _profiles[index];
        var deleted_name = profile.name;
        var was_current = deleted_name == _current_name;
        _delete_user_dir(profile);
        _read_only_profile_ids.Remove(profile.id);
        _profiles.RemoveAt(index);
        if (was_current)
        {
            _current_name = _profiles.Count > 0 ? _profiles[0].name : "";
        }
        save_users();
        EmitSignal(SignalName.UsersChanged);
        CoreEvents.emit(CoreEvents.USER_DELETED, new GodotDictionary
        {
            { (Variant)"name", (Variant)deleted_name },
        });
        CoreEvents.emit(CoreEvents.USER_LIST_CHANGED, new GodotDictionary());
        if (was_current)
        {
            EmitSignal(SignalName.CurrentUserChanged, _current_name);
            CoreEvents.emit(CoreEvents.USER_SWITCHED, new GodotDictionary
            {
                { (Variant)"name", (Variant)_current_name },
                { (Variant)"previous", (Variant)deleted_name },
            });
        }
        Log.Info($"用户系统：已删除用户「{deleted_name}」");
        return "";
    }

    /// <summary>
    /// 切换当前用户；成功返回空串，失败返回原因。
    /// 存档由调用方在切换前自己保存（当前只有用户档本身，`save_users()` 已经在内部处理）。
    /// </summary>
    public string switch_user(string user_name)
    {
        if (_read_only)
        {
            return READ_ONLY_ERROR;
        }
        var index = _find_index(normalize_name(user_name));
        if (index < 0)
        {
            return "用户不存在";
        }

        var canonical = _profiles[index].name;
        if (canonical == _current_name)
        {
            return "";
        }
        var previous = _current_name;
        _current_name = canonical;
        save_users();
        EmitSignal(SignalName.CurrentUserChanged, _current_name);
        CoreEvents.emit(CoreEvents.USER_SWITCHED, new GodotDictionary
        {
            { (Variant)"name", (Variant)canonical },
            { (Variant)"previous", (Variant)previous },
        });
        Log.Info($"用户系统：切换到「{_current_name}」");
        return "";
    }
    //endregion

    //region 落盘

    /// <summary>
    /// 读 `user://users.json`：索引只给 id / 名字，完整档从各自的 `profile.json` 读。
    /// 旧版 v1（整份档在索引里）启动时拆到个人档并重写成 v2 索引；
    /// 文件不存在 / 损坏 / 版本过高都按「没有用户」处理，不静默覆盖。
    /// </summary>
    public void load_users()
    {
        _profiles.Clear();
        _current_name = "";
        _next_id = 1;
        _read_only = false;
        _read_only_profile_ids.Clear();

        if (!FileAccess.FileExists(USERS_PATH))
        {
            return;
        }
        var file = FileAccess.Open(USERS_PATH, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            Log.Error($"用户系统：读不到 {USERS_PATH}（错误码 {(int)FileAccess.GetOpenError()}），本次按没有用户处理");
            return;
        }
        var text = file.GetAsText();
        file.Close();

        var json = new Json();
        if (json.Parse(text) != Error.Ok)
        {
            Log.Error($"用户系统：{USERS_PATH} 解析失败（第 {json.GetErrorLine()} 行：{json.GetErrorMessage()}），本次按没有用户处理");
            return;
        }
        if (json.Data.VariantType != Variant.Type.Dictionary)
        {
            Log.Error($"用户系统：{USERS_PATH} 根节点不是对象，本次按没有用户处理");
            return;
        }

        var data = json.Data.AsGodotDictionary();
        var version = gd_int(data.GetValueOrDefault("version", 0));
        if (version > USERS_VERSION)
        {
            _read_only = true;
            Log.Error($"用户系统：{USERS_PATH} 版本 {version} 高于本程序支持的 {USERS_VERSION}，进入只读模式（拒绝覆盖）");
            return;
        }
        var legacy = version < USERS_VERSION;
        if (legacy)
        {
            Log.Info($"用户系统：{USERS_PATH} 是旧版（v{version}），启动时拆分到各用户目录");
        }

        var saved_next_id = Math.Max(gd_int(data.GetValueOrDefault("next_id", 1)), 1);
        var max_id = 0;
        var used_ids = new HashSet<int>();
        var saved_users = data.GetValueOrDefault("users", new GodotArray());
        if (saved_users.VariantType == Variant.Type.Array)
        {
            foreach (Variant entry in saved_users.AsGodotArray())
            {
                if (entry.VariantType != Variant.Type.Dictionary)
                {
                    continue;
                }
                var entry_dict = entry.AsGodotDictionary();
                PlayerProfile indexed;
                if (legacy)
                {
                    // 旧档整份字段都在索引里，先拿它当个人档的初值
                    indexed = PlayerProfile.from_dict(entry_dict);
                }
                else
                {
                    indexed = new PlayerProfile();
                    indexed.id = Math.Max(gd_int(entry_dict.GetValueOrDefault("id", 0)), 0);
                    indexed.name = gd_string(entry_dict.GetValueOrDefault("name", ""));
                }
                if (string.IsNullOrEmpty(indexed.name))
                {
                    Log.Warn($"用户系统：{USERS_PATH} 里有一条空用户名，已跳过");
                    continue;
                }
                if (_find_index(indexed.name) >= 0)
                {
                    Log.Warn($"用户系统：用户名「{indexed.name}」重复，已跳过");
                    continue;
                }
                if (indexed.id <= 0)
                {
                    indexed.id = saved_next_id;
                }
                if (used_ids.Contains(indexed.id))
                {
                    var reassigned = Math.Max(saved_next_id, max_id + 1);
                    Log.Warn($"用户系统：用户「{indexed.name}」的 id {indexed.id} 重复，改用 {reassigned}");
                    indexed.id = reassigned;
                }
                used_ids.Add(indexed.id);
                _ensure_user_dir(indexed);

                var profile = indexed;
                if (legacy && !FileAccess.FileExists(_profile_path(indexed)))
                {
                    // 迁移：整份旧档写进个人档；已有个人档时以它为准（上次迁移中断过）
                    if (_write_profile(indexed))
                    {
                        Log.Info($"用户系统：迁移用户「{indexed.name}」→ {_profile_path(indexed)}");
                    }
                }
                else
                {
                    profile = _load_profile(indexed);
                }
                _profiles.Add(profile);
                max_id = Math.Max(max_id, indexed.id);
            }
        }
        _next_id = Math.Max(saved_next_id, max_id + 1);

        var saved_current = gd_string(data.GetValueOrDefault("current", ""));
        var current_index = _find_index(saved_current);
        var needs_rewrite = legacy;
        if (current_index >= 0)
        {
            _current_name = _profiles[current_index].name;
        }
        else if (_profiles.Count > 0)
        {
            _current_name = _profiles[0].name;
            Log.Warn($"用户系统：当前用户「{saved_current}」不存在，改用「{_current_name}」");
            needs_rewrite = true;
        }
        else
        {
            _current_name = "";
        }
        Log.Info($"用户系统：已加载 {_profiles.Count} 个用户（当前：{(!string.IsNullOrEmpty(_current_name) ? _current_name : "无")}）");
        if (needs_rewrite)
        {
            save_users();
        }
    }

    /// <summary>把每份个人档与用户索引写回磁盘：先写个人档，避免索引指向还没有内容的目录。</summary>
    public void save_users()
    {
        if (_read_only)
        {
            Log.Error($"用户系统：存档版本高于本程序，处于只读模式，跳过写入 {USERS_PATH}");
            return;
        }
        CoreEvents.emit(CoreEvents.SAVE_BEFORE_WRITE, new GodotDictionary
        {
            { (Variant)"target", (Variant)new StringName("users") },
            { (Variant)"path", (Variant)USERS_PATH },
        });
        foreach (var profile in _profiles)
        {
            _write_profile(profile);
        }
        var users = new GodotArray();
        foreach (var profile in _profiles)
        {
            users.Add(new GodotDictionary
            {
                { (Variant)"id", (Variant)profile.id },
                { (Variant)"name", (Variant)profile.name },
            });
        }
        var data = new GodotDictionary
        {
            { (Variant)"version", (Variant)USERS_VERSION },
            { (Variant)"current", (Variant)_current_name },
            { (Variant)"next_id", (Variant)_next_id },
            { (Variant)"users", (Variant)users },
        };
        var file = FileAccess.Open(USERS_PATH, FileAccess.ModeFlags.Write);
        if (file == null)
        {
            Log.Error($"用户系统：写不了 {USERS_PATH}（错误码 {(int)FileAccess.GetOpenError()}）");
            CoreEvents.emit(CoreEvents.SAVE_AFTER_WRITE, new GodotDictionary
            {
                { (Variant)"target", (Variant)new StringName("users") },
                { (Variant)"path", (Variant)USERS_PATH },
                { (Variant)"ok", (Variant)false },
            });
            return;
        }
        file.StoreString(Json.Stringify(data, "\t"));
        file.Close();
        CoreEvents.emit(CoreEvents.SAVE_AFTER_WRITE, new GodotDictionary
        {
            { (Variant)"target", (Variant)new StringName("users") },
            { (Variant)"path", (Variant)USERS_PATH },
            { (Variant)"ok", (Variant)true },
        });
    }

    /// <summary>
    /// 读 `user://users/&lt;id&gt;/profile.json`；缺文件 / 损坏 / 版本过高时退回索引里的初值，
    /// 损坏与高版本的文件标记为只读，不让 `save_users()` 覆盖它。
    /// </summary>
    private PlayerProfile _load_profile(PlayerProfile indexed)
    {
        var path = _profile_path(indexed);
        if (!FileAccess.FileExists(path))
        {
            Log.Warn($"用户系统：个人档 {path} 不存在，按索引重建（进度走默认值）");
            return indexed;
        }
        var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (file == null)
        {
            Log.Error($"用户系统：读不到个人档 {path}（错误码 {(int)FileAccess.GetOpenError()}），该文件只读");
            _read_only_profile_ids.Add(indexed.id);
            return indexed;
        }
        var text = file.GetAsText();
        file.Close();
        var json = new Json();
        if (json.Parse(text) != Error.Ok)
        {
            Log.Error($"用户系统：个人档 {path} 解析失败（第 {json.GetErrorLine()} 行：{json.GetErrorMessage()}），该文件只读");
            _read_only_profile_ids.Add(indexed.id);
            return indexed;
        }
        if (json.Data.VariantType != Variant.Type.Dictionary)
        {
            Log.Error($"用户系统：个人档 {path} 根节点不是对象，该文件只读");
            _read_only_profile_ids.Add(indexed.id);
            return indexed;
        }
        var data = json.Data.AsGodotDictionary();
        var version = gd_int(data.GetValueOrDefault("version", 0));
        if (version > PROFILE_VERSION)
        {
            _read_only_profile_ids.Add(indexed.id);
            Log.Error($"用户系统：个人档 {path} 版本 {version} 高于本程序支持的 {PROFILE_VERSION}，该文件只读");
            return indexed;
        }
        var profile = PlayerProfile.from_dict(data);
        // 名字 / id 的权威在索引：改名不会漏写个人档，手改个人档也不会造成索引重名
        profile.id = indexed.id;
        profile.name = indexed.name;
        return profile;
    }

    /// <summary>写一份个人档；只读档跳过，避免高版本 / 损坏的文件被旧程序覆盖。</summary>
    private bool _write_profile(PlayerProfile profile)
    {
        if (_read_only_profile_ids.Contains(profile.id))
        {
            return false;
        }
        var path = _profile_path(profile);
        _ensure_user_dir(profile);
        var data = new GodotDictionary
        {
            { (Variant)"version", (Variant)PROFILE_VERSION },
        };
        data.Merge(profile.to_dict());
        var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (file == null)
        {
            Log.Error($"用户系统：写不了个人档 {path}（错误码 {(int)FileAccess.GetOpenError()}）");
            return false;
        }
        file.StoreString(Json.Stringify(data, "\t"));
        file.Close();
        return true;
    }
    //endregion

    //region 内部工具

    /// <summary>不区分大小写地找用户名下标；找不到返回 -1</summary>
    private int _find_index(string user_name)
    {
        if (string.IsNullOrEmpty(user_name))
        {
            return -1;
        }
        var key = user_name.ToLowerInvariant();
        for (var i = 0; i < _profiles.Count; i++)
        {
            if (_profiles[i].name.ToLowerInvariant() == key)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>个人档完整路径：`&lt;dir&gt;/profile.json`</summary>
    private string _profile_path(PlayerProfile profile)
    {
        return get_user_dir(profile).PathJoin(PROFILE_FILE_NAME);
    }

    /// <summary>新建用户时建存档目录（`user://users/&lt;id&gt;/`），后续存档直接往里写</summary>
    private void _ensure_user_dir(PlayerProfile profile)
    {
        var path = get_user_dir(profile);
        if (DirAccess.DirExistsAbsolute(path))
        {
            return;
        }
        var err = DirAccess.MakeDirRecursiveAbsolute(path);
        if (err != Error.Ok)
        {
            Log.Error($"用户系统：创建用户目录失败 {path}（错误码 {(int)err}）");
        }
    }

    /// <summary>删用户时连存档目录一起删（原版 `PlayerInfo::DeleteUserFiles` 的等价物）</summary>
    private void _delete_user_dir(PlayerProfile profile)
    {
        var path = get_user_dir(profile);
        if (DirAccess.DirExistsAbsolute(path))
        {
            _delete_dir_recursive(path);
        }
    }

    private void _delete_dir_recursive(string path)
    {
        var dir = DirAccess.Open(path);
        if (dir == null)
        {
            Log.Warn($"用户系统：打不开要删除的目录 {path}");
            return;
        }
        foreach (var file_name in dir.GetFiles())
        {
            var err = DirAccess.RemoveAbsolute(path.PathJoin(file_name));
            if (err != Error.Ok)
            {
                Log.Warn($"用户系统：删除文件失败 {path.PathJoin(file_name)}（错误码 {(int)err}）");
            }
        }
        foreach (var sub_name in dir.GetDirectories())
        {
            _delete_dir_recursive(path.PathJoin(sub_name));
        }
        var err_dir = DirAccess.RemoveAbsolute(path);
        if (err_dir != Error.Ok)
        {
            Log.Warn($"用户系统：删除目录失败 {path}（错误码 {(int)err_dir}）");
        }
    }
    //endregion

    //region 宽松取值（GDScript `int() / bool() / str()` 的等价物）
    //
    // 索引 / 个人档都是玩家存档：手改过、写坏过也要能读，宁可「脏字段回默认值」也不能抛异常。
    // GDScript 的 int()/bool() 对任何类型都返回一个值，而 Variant.AsInt32() 遇到字符串会抛
    // InvalidCastException。三处存档类各留一份，语义完全一致。

    /// <summary>等价 GDScript `int(value)`：Nil→0、Bool→0/1、Int/Float→截断、String→前导数字、其它→0</summary>
    private static int gd_int(Variant value)
    {
        switch (value.VariantType)
        {
            case Variant.Type.Bool:
                return value.AsBool() ? 1 : 0;
            case Variant.Type.Int:
                return (int)value.AsInt64();
            case Variant.Type.Float:
                return (int)value.AsDouble();
            case Variant.Type.String:
            case Variant.Type.StringName:
                return value.AsString().ToInt();
            default:
                return 0;
        }
    }

    /// <summary>等价 GDScript `str(value)`：字符串 / StringName 原样，其余走 Variant 的文本形式</summary>
    private static string gd_string(Variant value)
    {
        if (value.VariantType == Variant.Type.Nil)
        {
            return "";
        }
        if (value.VariantType == Variant.Type.String || value.VariantType == Variant.Type.StringName)
        {
            return value.AsString();
        }
        return value.ToString();
    }
    //endregion
}
