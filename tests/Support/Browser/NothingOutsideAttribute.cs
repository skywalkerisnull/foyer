using System.Reflection;
using Xunit.v3;

[assembly: Foyer.Tests.NothingOutside]

namespace Foyer.Tests;

/// <summary>On every test of a browser suite: it fails if a page asked for something outside this machine, which most would never notice.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class NothingOutsideAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest, IXunitTest test) => ToThisMachine.NothingOutside();
}
