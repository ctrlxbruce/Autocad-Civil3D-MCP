using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Civil3DMcp.Handlers
{
    /// <summary>
    /// code.api_lookup: search the AutoCAD and Civil 3D .NET API that is loaded right now, so Claude can check a
    /// class, method or property (and whether it is static) before writing C#. Reads metadata only.
    /// </summary>
    public static class ApiLookupHandler
    {
        sealed class Entry { public string Type, Member, Signature; }

        static List<Entry> _index;

        static List<Entry> Index()
        {
            if (_index != null) return _index;
            var list = new List<Entry>();
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var an = asm.GetName().Name ?? "";
                // AutoCAD (acdbmgd, acmgd, accoremgd) and every Civil 3D / AEC managed library (AeccDbMgd,
                // AeccDataShortcutMgd, AecBaseMgd...).
                if (!(an.StartsWith("acdbmgd") || an.StartsWith("acmgd") || an.StartsWith("accoremgd")
                      || (an.StartsWith("Aec") && an.EndsWith("Mgd"))))
                    continue;
                Type[] types;
                try { types = asm.GetExportedTypes(); } catch { continue; }
                foreach (var t in types)
                {
                    list.Add(new Entry { Type = t.FullName, Member = "", Signature = Describe(t) });
                    MemberInfo[] members;
                    try { members = t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly); }
                    catch { continue; }
                    foreach (var m in members)
                    {
                        if (m is MethodInfo mi && mi.IsSpecialName) continue;          // property get/set, operators
                        var sig = Signature(t, m);
                        if (sig != null) list.Add(new Entry { Type = t.FullName, Member = m.Name, Signature = sig });
                    }
                }
            }
            return _index = list;
        }

        static string Describe(Type t) =>
            (t.IsEnum ? "enum " : t.IsInterface ? "interface " : t.IsValueType ? "struct " : t.IsAbstract && t.IsSealed ? "static class " : "class ")
            + t.FullName + (t.BaseType != null && t.BaseType != typeof(object) && !t.IsEnum && !t.IsValueType ? " : " + t.BaseType.Name : "");

        static string Name(Type t)
        {
            if (t == null) return "void";
            if (!t.IsGenericType) return t.Name;
            return t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(Name)) + ">";
        }

        static string Signature(Type owner, MemberInfo m)
        {
            switch (m)
            {
                case MethodInfo mi:
                    return (mi.IsStatic ? "static " : "") + Name(mi.ReturnType) + " " + owner.Name + "." + mi.Name
                           + "(" + string.Join(", ", mi.GetParameters().Select(p => Name(p.ParameterType) + " " + p.Name)) + ")";
                case PropertyInfo pi:
                    var get = pi.GetGetMethod(); var set = pi.GetSetMethod();
                    bool st = (get ?? set)?.IsStatic == true;
                    return (st ? "static " : "") + Name(pi.PropertyType) + " " + owner.Name + "." + pi.Name
                           + " { " + (get != null ? "get; " : "") + (set != null ? "set; " : "") + "}";
                case ConstructorInfo ci:
                    return "new " + owner.Name + "(" + string.Join(", ", ci.GetParameters().Select(p => Name(p.ParameterType) + " " + p.Name)) + ")";
                case FieldInfo fi when owner.IsEnum:
                    return fi.IsSpecialName ? null : owner.Name + "." + fi.Name;
                case FieldInfo fi:
                    return (fi.IsStatic ? "static " : "") + Name(fi.FieldType) + " " + owner.Name + "." + fi.Name;
                case EventInfo ei:
                    return "event " + Name(ei.EventHandlerType) + " " + owner.Name + "." + ei.Name;
                default:
                    return null;
            }
        }

        [Tool("code.api_lookup", ReadOnly = true)]
        public static object Lookup(Args a, Ctx c)
        {
            var index = Index();
            if (a.Has("type"))
            {
                int limit = Math.Max(1, Math.Min(a.Int("limit", 150), 400));
                // Every member of one type, e.g. "CogoPointCollection" or "Autodesk.Civil.DatabaseServices.TinSurface".
                var tn = a.Str("type");
                var hits = index.Where(e => e.Type == tn || e.Type.EndsWith("." + tn, StringComparison.Ordinal)
                                        || e.Type.EndsWith("+" + tn, StringComparison.Ordinal)).ToList();   // nested classes
                if (hits.Count == 0) throw new ArgumentException($"No loaded API type named '{tn}'. Search with query instead.");
                var types = hits.Select(e => e.Type).Distinct().ToList();
                return new
                {
                    types = hits.Where(e => e.Member == "").Select(e => e.Signature).ToList(),
                    members = hits.Where(e => e.Member != "").Select(e => e.Signature).Take(limit).ToList(),
                    more = Math.Max(0, hits.Count(e => e.Member != "") - limit),
                    note = types.Count > 1 ? "Several types have this name; use the full name to pick one." : null
                };
            }
            int max = Math.Max(1, Math.Min(a.Int("limit", 25), 120));
            var words = (a.NeedStr("query") ?? "").Split(new[] { ' ', '.', ',' }, StringSplitOptions.RemoveEmptyEntries)
                                                    .Select(w => w.ToLowerInvariant()).ToList();
            if (words.Count == 0) throw new ArgumentException("query needs one or more words, e.g. 'ImportPoints' or 'surface elevation'.");
            var scored = new List<(int score, Entry e)>();
            foreach (var e in index)
            {
                string member = e.Member.ToLowerInvariant(), type = e.Type.ToLowerInvariant();
                int score = 0;
                foreach (var w in words)
                {
                    if (member == w) score += 10;
                    else if (member.Contains(w)) score += 5;
                    else if (type.EndsWith("." + w)) score += 6;
                    else if (type.Contains(w)) score += 2;
                    else { score = 0; break; }                                       // every word must match
                }
                if (score > 0) scored.Add((score - (e.Member == "" ? 0 : 1) + (type.StartsWith("autodesk.civil") ? 1 : 0), e));
            }
            var top = scored.OrderByDescending(s => s.score).ThenBy(s => s.e.Type.Length).Take(max).Select(s => s.e.Signature).ToList();
            return new
            {
                results = top,
                more = Math.Max(0, scored.Count - top.Count),
                note = top.Count == 0 ? "Nothing matched; try fewer or other words." : "\"static\" members are called on the type, not on an object."
            };
        }
    }
}
