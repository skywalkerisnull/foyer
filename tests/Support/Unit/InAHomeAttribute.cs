using System.Reflection;
using Xunit.v3;

[assembly: Foyer.Tests.InAHome]

namespace Foyer.Tests;

/// <summary>A unit test has no request to say which home it's for, so each is in one that's made up, but for those that are about having none.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class InAHomeAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (!methodUnderTest.DeclaringType!.IsDefined(typeof(InNoHomeAttribute))) CurrentHome.Be(Guid.Parse("0199e000-0000-7000-8000-0000000000aa"));
    }
}

[AttributeUsage(AttributeTargets.Class)]
internal sealed class InNoHomeAttribute : Attribute;
