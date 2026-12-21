namespace TOfont.WinUI.Tools.McpTool;

/// <summary>MCP 会话共享注册表 — 同一配置名在 McpPage / Dla16Page 间复用同一个会话（同一子进程）</summary>
public static class McpSessionHub
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, McpSessionService> Sessions = new(StringComparer.Ordinal);

    /// <summary>
    /// 取得（或创建）指定配置名的共享会话。
    /// 已有会话正在运行则直接复用；已停止且配置内容已变更时替换为新会话（旧会话异步释放）。
    /// </summary>
    public static McpSessionService GetOrCreate(McpServerConfig config)
    {
        McpSessionService? stale = null;
        McpSessionService session;
        lock (Sync)
        {
            if (Sessions.TryGetValue(config.Name, out var existing))
            {
                if (existing.IsRunning || SameSettings(existing.Config, config))
                    return existing;
                Sessions.Remove(config.Name);
                stale = existing;
            }
            session = new McpSessionService(config);
            Sessions[config.Name] = session;
        }

        if (stale != null)
            _ = DisposeQuietlyAsync(stale);
        return session;
    }

    /// <summary>取得当前已登记的会话（不存在返回 null）</summary>
    public static McpSessionService? Find(string name)
    {
        lock (Sync)
            return Sessions.GetValueOrDefault(name);
    }

    /// <summary>停止并释放全部会话（应用退出时调用）</summary>
    public static async Task StopAllAsync()
    {
        McpSessionService[] all;
        lock (Sync)
        {
            all = Sessions.Values.ToArray();
            Sessions.Clear();
        }
        foreach (var session in all)
        {
            try
            {
                await session.StopAsync();
            }
            catch
            {
            }
        }
    }

    private static bool SameSettings(McpServerConfig a, McpServerConfig b) =>
        a.Name == b.Name &&
        a.Command == b.Command &&
        a.WorkingDirectory == b.WorkingDirectory &&
        a.Args.SequenceEqual(b.Args) &&
        a.EnvironmentVariables.SequenceEqual(b.EnvironmentVariables);

    private static async Task DisposeQuietlyAsync(McpSessionService session)
    {
        try
        {
            await session.DisposeAsync();
        }
        catch
        {
        }
    }
}
