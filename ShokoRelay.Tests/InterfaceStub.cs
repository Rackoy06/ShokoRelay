using System.Reflection;

namespace ShokoRelay.Tests;

internal class InterfaceStub : DispatchProxy
{
    public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);

    public static T Create<T>(Action<InterfaceStub>? configure = null)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, InterfaceStub>();
        configure?.Invoke((InterfaceStub)(object)proxy);
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod == null)
            return null;

        string name = targetMethod.Name;
        if (name.StartsWith("get_", StringComparison.Ordinal) && Values.TryGetValue(name[4..], out var getter))
            return getter;
        if (name.StartsWith("set_", StringComparison.Ordinal) && args is { Length: > 0 })
        {
            Values[name[4..]] = args[0];
            return null;
        }

        if (Values.TryGetValue(name, out var method))
        {
            if (method is Func<object?[]?, object?> callback)
                return callback(args);
            if (method is Delegate generic)
                return generic.DynamicInvoke(args ?? []);
            return method;
        }

        Type returnType = targetMethod.ReturnType;
        if (returnType == typeof(void))
            return null;
        if (returnType == typeof(string))
            return string.Empty;
        if (returnType.IsValueType)
            return Activator.CreateInstance(returnType);
        if (returnType.IsArray)
            return Array.CreateInstance(returnType.GetElementType()!, 0);
        if (returnType.IsGenericType)
        {
            Type definition = returnType.GetGenericTypeDefinition();
            if (definition == typeof(IEnumerable<>) || definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>) || definition == typeof(IList<>) || definition == typeof(List<>))
                return Activator.CreateInstance(typeof(List<>).MakeGenericType(returnType.GetGenericArguments()[0]));
        }

        return null;
    }
}
