using Opc.Ua;
using UaCourse.Models;

namespace UaCourse;

internal sealed partial class PlantNodeManager
{
    private BaseDataVariableState boundProfile = null!, boundRecipe = null!;
    private long boundEventTick;
    private void BindCourse(NodeState plant)
    {
        var children = new List<BaseInstanceState>();
        reactor.GetChildren(SystemContext, children);
        boundProfile = (BaseDataVariableState)children.Single(n => n.BrowseName.Name == "Profile");
        boundRecipe = (BaseDataVariableState)children.Single(n => n.BrowseName.Name == "BatchRecipe");
        MethodState Find(string name) => (MethodState)children.Single(n => n.BrowseName.Name == name);
        setpoint.OnWriteValue = (ISystemContext context, NodeState node, NumericRange range, QualifiedName encoding,
            ref object value, ref StatusCode status, ref DateTime timestamp) =>
        {
            if (value is not double target) return StatusCodes.BadTypeMismatch;
            if (range != NumericRange.Empty) return StatusCodes.BadIndexRangeInvalid;
            var result = binding!.WriteSetpoint(target);
            if (StatusCode.IsGood(result)) { timestamp = DateTime.UtcNow; UpdateBound(); }
            return result;
        };
        // Profile and BatchRecipe remain UA read-only as in S9a. Internal writes use the same
        // validated coordinator API; LoadRecipe is the original structured UA write surface.
        Find("Start").OnCallMethod = (ISystemContext context, MethodState method, IList<object> input, IList<object> output) =>
        {
            lock (Lock)
            {
                var result = binding!.Start();
                if (StatusCode.IsGood(result)) { UpdateBound(); output[0] = true; Emit("Reactor started", 100); }
                return result;
            }
        };
        Find("Stop").OnCallMethod = (ISystemContext context, MethodState method, IList<object> input, IList<object> output) =>
        {
            lock (Lock)
            {
                var result = binding!.Stop();
                if (StatusCode.IsGood(result)) { UpdateBound(); Emit("Reactor stopped", 200); }
                return result;
            }
        };
        Find("ApplyRecipe").OnCallMethod = (ISystemContext context, MethodState method, IList<object> input, IList<object> output) =>
        {
            lock (Lock)
            {
                if (input[0] is not double target) return StatusCodes.BadTypeMismatch;
                var result = binding!.ApplyRecipe(target);
                if (StatusCode.IsGood(result)) { UpdateBound(); output[0] = target; Emit($"Recipe applied: {target:F1} °C", 300); }
                return result;
            }
        };
        Find("LoadRecipe").OnCallMethod = (ISystemContext context, MethodState method, IList<object> input, IList<object> output) =>
        {
            lock (Lock)
            {
                var decoded = input[0] is RecipeData direct ? direct : ExtensionObject.ToEncodeable(input[0] as ExtensionObject) as RecipeData;
                if (decoded is null) return StatusCodes.BadTypeMismatch;
                var result = binding!.LoadRecipe(decoded);
                if (StatusCode.IsGood(result)) { UpdateBound(); output[0] = decoded.Revision; Emit($"Recipe loaded: {decoded.Name} r{decoded.Revision}", 300); }
                return result;
            }
        };
    }
    private void UpdateBound()
    {
        // A UA method can hold the node lock while awaiting the queue. The simulation must
        // never wait for that lock; the method publishes the committed snapshot itself.
        if (!Monitor.TryEnter(Lock)) return;
        try
        {
            var s = binding!.Snapshot;
            Set(temperature, s.Temperature); Set(setpoint, s.Setpoint); Set(running, s.Running);
            if (!((double[])boundProfile.Value).SequenceEqual(s.Profile)) Set(boundProfile, s.Profile);
            var current = ExtensionObject.ToEncodeable(boundRecipe.Value as ExtensionObject) as RecipeData;
            if (current is null || !current.IsEqual(s.Recipe)) Set(boundRecipe, new ExtensionObject(s.Recipe));
            foreach (var signal in waterSignals) Set(signal, s.Water[$"WaterPlant.{signal.BrowseName.Name}"]);
            if (s.Tick / 4 > boundEventTick / 4) Emit($"Temperature: {s.Temperature:F2} °C", 100);
            boundEventTick = s.Tick;
        }
        finally { Monitor.Exit(Lock); }
    }
}
