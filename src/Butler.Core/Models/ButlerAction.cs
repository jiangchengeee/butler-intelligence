namespace Butler.Core.Models;

/// <summary>一个可执行动作。Type 示例：open_url / launch_app / close_app / run_script / set_system / clean_cache / shutdown。</summary>
public sealed record ButlerAction(string Type, string Payload);
