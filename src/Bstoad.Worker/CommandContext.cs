namespace Bstoad.Worker;

public enum CommandKind { Sync, MatchAd, MigrateMarker, InitConfig, ProtectConfig, Gui, TestAlert, Listen, ProbeEmployee }

public sealed class CommandContext
{
    public CommandKind Command { get; init; } = CommandKind.Sync;
    public bool Apply { get; init; }
    public bool Full { get; init; }
    public bool OrgsOnly { get; init; }
    public bool UsersOnly { get; init; }
    public bool LeaversOnly { get; init; }
    public string[] OnlyEmployeeIds { get; init; } = Array.Empty<string>();
    public string[] ProbeUserIds { get; init; } = Array.Empty<string>();

    /// <summary>各命令允许的参数（--help 任何命令都可用）。</summary>
    private static readonly Dictionary<CommandKind, string[]> AllowedOptions = new()
    {
        [CommandKind.Sync] = new[] { "--apply", "--full", "--orgs-only", "--users-only", "--leavers-only", "--only" },
        [CommandKind.Listen] = new[] { "--apply", "--only" },
        [CommandKind.MatchAd] = new[] { "--apply" },
        [CommandKind.MigrateMarker] = new[] { "--apply" },
        [CommandKind.ProbeEmployee] = new[] { "--user-id" },
    };

    public static CommandContext Parse(string[] args)
    {
        var cmd = CommandKind.Sync;
        var apply = false;
        var full = false;
        var orgsOnly = false;
        var usersOnly = false;
        var leaversOnly = false;
        var only = new List<string>();
        var probeIds = new List<string>();
        var used = new List<string>();
        string? cmdName = null;

        void SetCommand(CommandKind kind, string name)
        {
            if (cmdName != null && cmdName != name)
            {
                Console.Error.WriteLine($"错误: 只能指定一个命令，同时出现了「{cmdName}」和「{name}」");
                Environment.Exit(2);
            }
            cmd = kind;
            cmdName = name;
        }

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            switch (a)
            {
                case "sync": SetCommand(CommandKind.Sync, a); break;
                case "match-ad": SetCommand(CommandKind.MatchAd, a); break;
                case "migrate-marker": SetCommand(CommandKind.MigrateMarker, a); break;
                case "init-config": SetCommand(CommandKind.InitConfig, a); break;
                case "protect-config": SetCommand(CommandKind.ProtectConfig, a); break;
                case "gui": SetCommand(CommandKind.Gui, a); break;
                case "test-alert": SetCommand(CommandKind.TestAlert, a); break;
                case "listen": SetCommand(CommandKind.Listen, a); break;
                case "probe-employee": SetCommand(CommandKind.ProbeEmployee, a); break;
                case "--user-id":
                    used.Add(a);
                    probeIds.AddRange(RequireList(args, ref i, a, "userId"));
                    break;
                case "--apply": used.Add(a); apply = true; break;
                case "--full": used.Add(a); full = true; break;
                case "--orgs-only": used.Add(a); orgsOnly = true; break;
                case "--users-only": used.Add(a); usersOnly = true; break;
                case "--leavers-only": used.Add(a); leaversOnly = true; break;
                case "--only":
                    used.Add(a);
                    // 试点过滤是安全开关：漏填工号时必须报错，不能退化成全员写入
                    only.AddRange(RequireList(args, ref i, a, "工号"));
                    break;
                case "-h":
                case "--help":
                    PrintHelp();
                    Environment.Exit(0);
                    break;
                default:
                    // 未知参数一律拒绝：--only=100、--Only、--onyl 之类若被静默忽略，试点会退化成全员写入
                    var hint = a.StartsWith("--only=", StringComparison.OrdinalIgnoreCase) ? "（请用空格分隔：--only 工号）"
                             : a.StartsWith("--user-id=", StringComparison.OrdinalIgnoreCase) ? "（请用空格分隔：--user-id userId）"
                             : "（参数区分大小写，可用 --help 查看）";
                    Console.Error.WriteLine($"错误: 不认识的参数「{a}」{hint}");
                    Environment.Exit(2);
                    break;
            }
        }

        // 每个命令只接受自己的参数：别的命令的参数若被静默忽略，同样会让试点退化成全员写入
        // （例如 sync --apply --full --user-id 100：--user-id 只属于 probe-employee）
        if (!AllowedOptions.TryGetValue(cmd, out var allowed)) allowed = Array.Empty<string>();
        foreach (var opt in used.Distinct())
        {
            if (allowed.Contains(opt)) continue;
            Console.Error.WriteLine($"错误: 「{cmdName ?? "sync"}」命令不支持参数 {opt}" +
                                    (allowed.Length > 0 ? $"（可用：{string.Join(" ", allowed)}）" : "（该命令不带参数）"));
            Environment.Exit(2);
        }

        if (orgsOnly && usersOnly)
        {
            Console.Error.WriteLine("错误: --orgs-only 和 --users-only 不能同时使用");
            Environment.Exit(2);
        }

        return new CommandContext
        {
            Command = cmd,
            Apply = apply,
            Full = full,
            OrgsOnly = orgsOnly,
            UsersOnly = usersOnly,
            LeaversOnly = leaversOnly,
            OnlyEmployeeIds = only.ToArray(),
            ProbeUserIds = probeIds.ToArray(),
        };
    }

    /// <summary>读取参数后面的逗号分隔列表；缺值、值以 -- 开头或列表为空时报错退出（退出码 2）。</summary>
    private static string[] RequireList(string[] args, ref int i, string option, string what)
    {
        var next = i + 1 < args.Length ? args[i + 1] : null;
        var items = next == null || next.StartsWith("--", StringComparison.Ordinal)
            ? Array.Empty<string>()
            : next.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (items.Length == 0)
        {
            Console.Error.WriteLine($"错误: {option} 后面必须跟{what}（多个用逗号分隔），例如 {option} 12345,67890");
            Environment.Exit(2);
        }
        i++;
        return items;
    }

    public static void PrintHelp()
    {
        Console.WriteLine(@"
BSTOAD · 北森 → AD 同步

用法:
  bstoad sync [--apply] [--full] [--orgs-only | --users-only] [--only 工号[,工号...]]
      默认子命令。
      --apply       实际写 AD（默认仅打印决策）
      --full        全量拉员工 + 跑离职差集（增量模式下差集不会运行）
      --orgs-only   只同步组织架构（建 OU 树），跳过员工和差集 ← 分层测试用
      --users-only  只同步员工，跳过建 OU（假设 OU 树已就绪） ← 分层测试用
      --only        试点：只处理指定工号（可逗号分隔多个），其他员工全部跳过，
                    离职差集自动禁用 ← 单人/小批量验证用
      --leavers-only 只处理离职员工（离职人员部门/离职状态），在职全部跳过
                    ← 先归档禁用存量离职人员用；建议配合 --full

  bstoad listen [--apply] [--only 工号[,工号...]]
      事件监听（常驻）：从事件服务拉取北森事件，有变动时自动增量同步到 AD
      需先在配置 EventFeed 段（图形界面「事件订阅」页）启用并填写地址和令牌
      由计划任务 BSTOAD-Events 开机自启；与定时同步共用同一把锁，不会并发写 AD
      不加 --apply 为干跑（只打印决策、不保存处理进度）；--only 用于试点

  bstoad probe-employee --user-id userId[,userId...]
      核对「按 userId 精确查询」用的北森接口（只读北森，不碰 AD）
      打印响应结构（值已隐去，可转发）和解析出的工号姓名（仅本机查看）

  bstoad match-ad [--apply]
      上线前预匹配：P1 SAM=工号 / P2 邮箱 → 回填 employeeID 到老账号
      仅回填 employeeID，不打纳管标记
      默认 dry-run，加 --apply 才真写

  bstoad migrate-marker [--apply]
      扫北森同步根 OU 下所有 employeeID 非空 + 启用的账号补打纳管标记
      默认 dry-run，加 --apply 才真写

  bstoad init-config
      在 exe 同目录生成 appsettings.json 配置模板（已存在则不覆盖）
      单文件分发时的第一步

  bstoad protect-config
      用 DPAPI(本机) 加密配置里的密钥、密码、告警 Webhook、事件服务令牌并写回
      加密后文件被拷走也无法解密；换服务器需重填明文再跑一次

  bstoad gui        打开图形界面（直接双击 exe 也会打开）
  bstoad test-alert 向已启用的告警渠道发送一条测试消息

  bstoad --help    显示帮助

分层测试推荐顺序:
  1. bstoad sync --orgs-only                 # 干跑看会建哪些 OU
  2. bstoad sync --orgs-only --apply         # 真建 OU 树，停下来去 AD 检查
  3. bstoad sync --users-only                # 干跑看决策树
  4. bstoad sync --users-only --apply --full # 真同步人员（全量）
");
    }
}
