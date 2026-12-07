using Godot;
using GodotDictionary = Godot.Collections.Dictionary;
using System.Collections.Generic;

namespace Pvz;

/// <summary>
/// 依赖解析：把「有哪些模组、各自要什么」算成「按什么顺序装、谁装不了」
///
/// 由 `ModLoader.prepare_install()` 调用一次，业务代码不用碰：纯计算，不装模组、不发事件、不碰注册表。
///
/// 输入 candidates（每项一个候选模组，对应源版字典
/// `{"id": String, "dir": String, "version": String, "deps": Array[ModDependency]}`，
/// C# 侧用强类型 <see cref="Candidate"/>，字段名保持一致）。
/// 输出（GodotDictionary，键与源版一致）：
///   order       Array[String]  可安装顺序：必需依赖一定在前面；同层按目录名升序（确定性优先）
///   skipped     Dictionary     id → 跳过原因（缺依赖 / 版本不符 / 循环依赖 / 依赖被跳过）
///   dependents  Dictionary     被依赖者 id → 直接依赖它的 id 列表（安装期级联跳过用）
///
/// 三条规则：
///   1. 必需依赖缺席或版本不符 → 本模组跳过；
///   2. 必需依赖被跳过 → 本模组连坐（沿依赖链传递，「半个依赖」没有意义）；
///   3. 依赖成环 → 环上的模组全部跳过（GDScript 里没有「先装一半」这回事）。
/// 可选依赖只影响顺序：缺席、被跳过都不连坐。
///
/// 排序用 Kahn 拓扑排序：每轮从入度为 0 的集合里取目录名最小的，所以同样的模组集合
/// 永远得到同样的顺序（加载条、日志、复现问题都靠这个）。
/// </summary>
public static class ModDependencySolver
{
    /// <summary>一个候选模组（源版候选字典 `{"id", "dir", "version", "deps"}` 的强类型版）</summary>
    public sealed class Candidate
    {
        public string id = "";
        public string dir = "";
        public string version = "";
        public List<ModDependency> deps = new();
    }

    /// <summary>解析并排序；`candidates` 里的 id 必须唯一（去重由 `ModLoader` 在扫描阶段做掉）</summary>
    public static GodotDictionary resolve(IReadOnlyList<Candidate> candidates)
    {
        var by_id = new Dictionary<string, Candidate>();
        var ids = new List<string>();
        var out_edges = new Dictionary<string, List<string>>();
        var indegree = new Dictionary<string, int>();
        var dependents = new Dictionary<string, List<string>>();
        var skipped = new Dictionary<string, string>();
        foreach (var cand in candidates)
        {
            by_id[cand.id] = cand;
            ids.Add(cand.id);
            out_edges[cand.id] = new List<string>();
            indegree[cand.id] = 0;
            dependents[cand.id] = new List<string>();
        }

        // 第一轮：判必需依赖在不在 / 版本够不够，顺带把图建起来
        foreach (var cand in candidates)
        {
            var cid = cand.id;
            foreach (var dep in cand.deps)
            {
                var provider = dep.mod_id;
                if (provider == cid)
                {
                    _mark_skipped(skipped, cid, "依赖了自己");
                    continue;
                }
                if (!by_id.TryGetValue(provider, out var provider_cand))
                {
                    if (dep.optional)
                    {
                        continue;
                    }
                    _mark_skipped(skipped, cid, $"缺少必需依赖「{provider}」");
                    continue;
                }
                var provider_version = provider_cand.version ?? "";
                if (!dep.optional && !dep.satisfies(provider_version))
                {
                    _mark_skipped(skipped, cid,
                        $"依赖「{provider}」版本不满足（需要 {dep.version_range}，实际 {provider_version}）");
                }
                // 排序边：默认「被依赖者 → 依赖者」，`before = true` 时反过来
                if (dep.before)
                {
                    _add_edge(out_edges, indegree, cid, provider);
                }
                else
                {
                    _add_edge(out_edges, indegree, provider, cid);
                }
                if (!dep.optional)
                {
                    dependents[provider].Add(cid);
                }
            }
        }

        // 第二轮：拓扑排序，同时把「上游被跳过」的连坐判掉
        var ready = new List<string>();
        foreach (var cid in ids)
        {
            if (indegree[cid] == 0)
            {
                ready.Add(cid);
            }
        }
        ready.Sort(System.StringComparer.Ordinal);
        var order = new List<string>();
        while (ready.Count > 0)
        {
            var cid = ready[0];
            ready.RemoveAt(0);
            if (!skipped.ContainsKey(cid))
            {
                _propagate_skip(cid, by_id[cid], skipped);
            }
            if (!skipped.ContainsKey(cid))
            {
                order.Add(cid);
            }
            foreach (var next in _out_list(out_edges, cid))
            {
                indegree[next] -= 1;
                if (indegree[next] == 0)
                {
                    ready.Add(next);
                    ready.Sort(System.StringComparer.Ordinal);
                }
            }
        }

        // 第三轮：排不出去的都在环里（或卡在环的下游），一起跳过
        var leftover = new List<string>();
        foreach (var cid in ids)
        {
            if (indegree[cid] > 0)
            {
                leftover.Add(cid);
            }
        }
        if (leftover.Count > 0)
        {
            leftover.Sort(System.StringComparer.Ordinal);
            var chain = string.Join(", ", leftover);
            foreach (var cid in leftover)
            {
                _mark_skipped(skipped, cid, $"循环依赖（{chain} 互相等待）");
            }
        }

        // 按候选顺序回填两张表（GDScript 的 Dictionary 保序，这里用 ids 顺序保证确定性）
        var skipped_table = new GodotDictionary();
        foreach (var cid in ids)
        {
            if (skipped.TryGetValue(cid, out var reason))
            {
                skipped_table[cid] = reason;
            }
        }
        var dependents_table = new GodotDictionary();
        foreach (var cid in ids)
        {
            var list = new Godot.Collections.Array<string>();
            foreach (var dependent in dependents[cid])
            {
                list.Add(dependent);
            }
            dependents_table[cid] = list;
        }
        var order_array = new Godot.Collections.Array<string>();
        foreach (var cid in order)
        {
            order_array.Add(cid);
        }
        return new GodotDictionary
        {
            { "order", order_array },
            { "skipped", skipped_table },
            { "dependents", dependents_table },
        };
    }

    /// <summary>必需依赖已被跳过 → 本模组也跳过（只记第一条原因，别把根因盖掉）</summary>
    private static void _propagate_skip(string cid, Candidate cand, Dictionary<string, string> skipped)
    {
        foreach (var dep in cand.deps)
        {
            if (dep.optional || !skipped.TryGetValue(dep.mod_id, out var reason))
            {
                continue;
            }
            _mark_skipped(skipped, cid, $"依赖「{dep.mod_id}」未能加载（{reason}）");
            return;
        }
    }

    /// <summary>没被跳过才记：一个模组可能同时踩多条，留第一条（通常就是根因）</summary>
    private static void _mark_skipped(Dictionary<string, string> skipped, string cid, string reason)
    {
        if (!skipped.ContainsKey(cid))
        {
            skipped[cid] = reason;
        }
    }

    /// <summary>加一条有向边 `from_id` 先于 `to_id`；重复边不重复计入度</summary>
    private static void _add_edge(Dictionary<string, List<string>> out_edges,
        Dictionary<string, int> indegree, string from_id, string to_id)
    {
        if (!out_edges.ContainsKey(from_id) || !out_edges.ContainsKey(to_id))
        {
            return;
        }
        var list = out_edges[from_id];
        if (list.Contains(to_id))
        {
            return;
        }
        list.Add(to_id);
        indegree[to_id] += 1;
    }

    private static List<string> _out_list(Dictionary<string, List<string>> out_edges, string cid)
    {
        return out_edges.TryGetValue(cid, out var list) ? list : new List<string>();
    }
}
