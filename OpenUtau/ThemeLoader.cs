using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OpenUtau.Colors;

namespace OpenUtau.App;

public interface IOudepLoader {
    void Load(string packagePath);
}

public static class OudepLoaderRegistry {
    private static readonly Dictionary<string, Func<IOudepLoader>> registry = new();

    public static void Register(string loaderName, Func<IOudepLoader> factory) {
        registry[loaderName] = factory;
    }

    public static IOudepLoader? Create(string loaderName) {
        return registry.TryGetValue(loaderName, out var f) ? f() : null;
    }

    public static void EnsureRegistered() {
        Register("ThemeLoader", () => new ThemeLoader());
    }

    public static Task LoadAllAsync() {
        EnsureRegistered();
        return Task.CompletedTask;
    }
}

public class CoreLoader : IOudepLoader {
    public void Load(string packagePath) { }
}

public class ThemeLoader : IOudepLoader {
    public void Load(string packagePath) { }
}
