using System;
using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;

/// <summary>内存宿主：模拟元素、Named Group、实例数据与嵌套事务，用于在无 ORD 环境下测试控制器。</summary>
public sealed class FakeHost : IDgnHost
{
    public sealed class Group { public RulerInstance Inst; public string Name; public HashSet<long> Members = new HashSet<long>(); }
    sealed class State
    {
        public Dictionary<string, Dictionary<string, Group>> Groups = new Dictionary<string, Dictionary<string, Group>>();
        public Dictionary<long, (string Model, MemberRole Role)> Elements = new Dictionary<long, (string, MemberRole)>();
        public HashSet<long> Hidden = new HashSet<long>();
        public List<(string Model, double[] S, double[] E, string Tpl)> Lines = new List<(string, double[], double[], string)>();
        public long NextId = 1000;
        public State Copy() => new State
        {
            Groups = Groups.ToDictionary(m => m.Key, m => m.Value.ToDictionary(g => g.Key, g => new Group { Inst = g.Value.Inst.Clone(), Name = g.Value.Name, Members = new HashSet<long>(g.Value.Members) })),
            Elements = new Dictionary<long, (string, MemberRole)>(Elements), Hidden = new HashSet<long>(Hidden), Lines = Lines.ToList(), NextId = NextId,
        };
    }
    State _s = new State(); readonly Stack<State> _tx = new Stack<State>();
    public SequenceRegistry Seq = new SequenceRegistry();
    public List<string> StatusLog = new List<string>(), MessageLog = new List<string>();
    public int CancelAfter = -1; int _calls; public string FailOnCreateModel;
    public bool FailNextOuterCommit;
    public int Undo => _tx.Count;

    public string DgnKey => "C:\\test.dgn";
    public string ActiveModel { get; set; } = "Default";
    public bool Is3D(string model) => true;
    public double UorMeters(string model) => 1e-5;
    public bool CanWrite(string model, out string id) { id = null; return true; }
    public void BeginTransaction(string label) => _tx.Push(_s.Copy());
    public void Commit()
    {
        if (_tx.Count == 1 && FailNextOuterCommit)
        {
            FailNextOuterCommit = false;
            throw new HostException("模拟 DGN 事务提交失败");
        }
        _tx.Pop();
    }
    public void Rollback() => _s = _tx.Pop();

    Dictionary<string, Group> M(string model) { if (!_s.Groups.TryGetValue(model, out var d)) _s.Groups[model] = d = new Dictionary<string, Group>(); return d; }
    public IReadOnlyDictionary<string, Group> GroupsIn(string model) => M(model);
    public int ElementCount => _s.Elements.Count;
    public IReadOnlyList<(string Model, double[] S, double[] E, string Tpl)> Lines => _s.Lines;
    public bool IsHidden(long id) => _s.Hidden.Contains(id);

    public RulerInstance CreateRuler(string model, RulerInstance inst, IList<Member> members, string groupName, IList<string> warnings)
    {
        if (model == FailOnCreateModel) throw new HostException("模拟创建失败");
        var n = inst.Clone(); n.GroupName = groupName; n.Members.Clear();
        var g = new Group { Inst = n, Name = groupName };
        foreach (var m in members) { long id = _s.NextId++; _s.Elements[id] = (model, m.Role); g.Members.Add(id); n.Members.Add(new MemberRecord(id, m.Role)); if (m.OddHidden) _s.Hidden.Add(id); }
        M(model)[n.InstanceId] = g; return n;
    }
    public RulerInstance RebuildRuler(string model, RulerInstance inst, IList<Member> members, IList<string> warnings)
    {
        var g = M(model)[inst.InstanceId];
        foreach (var id in g.Members) { _s.Elements.Remove(id); _s.Hidden.Remove(id); }
        M(model).Remove(inst.InstanceId);
        return CreateRuler(model, inst, members, inst.GroupName ?? g.Name, warnings);
    }
    public void UpdateInstanceData(string model, RulerInstance inst, string newGroupName = null)
    {
        var g = M(model)[inst.InstanceId]; var n = inst.Clone(); n.Members = g.Inst.Members; g.Inst = n; if (newGroupName != null) g.Name = n.GroupName = newGroupName;
    }
    public void SetLabelVisibility(string model, RulerInstance inst, ISet<long> hidden)
    {
        var g = M(model)[inst.InstanceId];
        foreach (var id in g.Members) if (hidden.Contains(id)) _s.Hidden.Add(id); else _s.Hidden.Remove(id);
        var n = inst.Clone(); n.Members = g.Inst.Members; g.Inst = n;
    }
    public void DeleteElements(string model, IEnumerable<long> ids) { foreach (var id in ids.ToList()) _s.Elements.Remove(id); }
    public void RemoveFromModuleGroup(string model, RulerInstance inst, IEnumerable<long> ids) { var g = M(model)[inst.InstanceId]; foreach (var id in ids.ToList()) g.Members.Remove(id); }
    public void DeleteGroupAndData(string model, RulerInstance inst) => M(model).Remove(inst.InstanceId);
    public void DrawLine(string model, double[] s, double[] e, string tpl) => _s.Lines.Add((model, s, e, tpl));

    public IEnumerable<RulerRecord> EnumerateRulers(string model) => M(model).Values.Select(g =>
    {
        var facts = new GroupFacts
        {
            Data = InstanceCodec.Decode(InstanceCodec.Encode(g.Inst)),
            CurrentGroupMembers = new HashSet<long>(g.Members),
            ExistingElements = new HashSet<long>(g.Inst.Members.Select(m => m.ElementId).Where(_s.Elements.ContainsKey)),
        };
        return new RulerRecord { Model = model, GroupName = g.Name, Facts = facts, Assessment = Completeness.Assess(facts),
                                 OddHiddenLabels = new HashSet<long>(g.Members.Where(_s.Hidden.Contains)) };
    }).ToList();
    public ISet<string> GroupNames(string model) => new HashSet<string>(M(model).Values.Select(g => g.Name));
    public SequenceRegistry LoadSequences() => Seq;
    public void SaveSequences(SequenceRegistry r) => Seq = r;
    public void Status(string t) => StatusLog.Add(t);
    public void Prompt(string t) { }
    public void Message(string t) => MessageLog.Add(t);
    public bool CancelRequested() => CancelAfter >= 0 && ++_calls > CancelAfter;
    public void Progress(int d, int t) { }
}
