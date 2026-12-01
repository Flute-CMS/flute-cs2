using System.Reflection;

namespace FluteConnect.Extensions;

/// Subscriptions to other plugins' events, bound by name at run time. There is no compile-time reference
/// to those plugins: ours must load when they are absent, and must not be pinned to one version of their API.
public sealed class PluginEvents
{
    private readonly List<(EventInfo Event, object Source, Delegate Handler)> _subscriptions = [];

    /// The type from every loaded assembly with that simple name. The type must be the one the other
    /// plugin itself uses, so it is looked up among loaded assemblies and never loaded from disk here.
    public static IEnumerable<Type> FindTypes(string assembly, string type)
        => AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => string.Equals(a.GetName().Name, assembly, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.GetType(type))
            .OfType<Type>();

    public static object? Get(object? target, string property)
        => target?.GetType().GetProperty(property)?.GetValue(target);

    /// Subscribes `receiver.method` to the event `contract` declares on `source`. The method takes
    /// `object` where the event passes a class we do not reference; a generic method is closed over
    /// the event's leading type arguments (needed for enums and structs). Throws when the event is gone or
    /// its shape changed.
    public void Subscribe(object source, Type contract, string eventName, object receiver, string method)
    {
        var ev = contract.GetEvent(eventName) ?? throw new MissingMemberException(contract.FullName, eventName);
        var target = receiver.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(receiver.GetType().FullName, method);
        if (target.IsGenericMethodDefinition)
            target = target.MakeGenericMethod(ev.EventHandlerType!.GetGenericArguments()[..target.GetGenericArguments().Length]);

        var handler = Delegate.CreateDelegate(ev.EventHandlerType!, receiver, target);
        ev.AddEventHandler(source, handler);
        _subscriptions.Add((ev, source, handler));
    }

    public void Clear()
    {
        foreach (var (ev, source, handler) in _subscriptions)
        {
            // The other plugin may already be unloaded.
            try { ev.RemoveEventHandler(source, handler); }
            catch (Exception) { }
        }

        _subscriptions.Clear();
    }
}
