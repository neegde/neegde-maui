using Microsoft.Extensions.DependencyInjection;

namespace neegde_maui;

public static class NeegdeMauiServices
{
    public static IServiceProvider? Provider { get; set; }

    public static T Get<T>() where T : notnull
        => Provider!.GetRequiredService<T>();
}
