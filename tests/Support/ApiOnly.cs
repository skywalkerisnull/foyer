using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Tests;

/// <summary>ADR-0002: a page shows only what an app could also ask for, so no component is given a way to the database.</summary>
public static class ApiOnly
{
    /// <summary>The components of <paramref name="part"/> that are given a database or an API's own service, each as "Page: Type".</summary>
    public static IReadOnlyList<string> Offenders(Assembly part) =>
    [
        .. from type in part.GetTypes()
           where typeof(IComponent).IsAssignableFrom(type)
           from given in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(p => p.IsDefined(typeof(InjectAttribute))).Select(p => p.PropertyType)
               .Concat(type.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType))
           where typeof(DbContext).IsAssignableFrom(given) || typeof(NpgsqlDataSource).IsAssignableFrom(given) || typeof(IServiceProvider).IsAssignableFrom(given)
               || given.BaseType?.DeclaringType?.CustomAttributes.Any(a => a.AttributeType.Name == "GeneratedCodeAttribute") == true
           select $"{type.Name}: {given.Name}",
    ];
}
