using System.Text;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

public class FileKindTests
{
    [Theory]
    [InlineData("a.csv", "25/12/2026,1.00,X", ImportFormat.Csv)]
    [InlineData("A.TXT", "25/12/2026,1.00,X", ImportFormat.Csv)]
    [InlineData("a.ofx", "OFXHEADER:100\n<OFX>", ImportFormat.Ofx)]
    [InlineData("a.qfx", "\uFEFF<?xml version=\"1.0\"?><?OFX?><OFX>", ImportFormat.Ofx)]
    [InlineData("a.csv", "<OFX>", ImportFormat.Ofx)]
    [InlineData("a.qif", "\n!Type:Bank\nD1", ImportFormat.Qif)]
    [InlineData("a.qif", "25/12/2026,1.00,X", null)]
    [InlineData("a.pdf", "%PDF-1.7, text", null)]
    [InlineData("a.csv", "PK\u0003\u0004\0\0,", null)]
    [InlineData("a.csv", "%PDF-1.7", null)]
    [InlineData("a.txt", "hello", null)]
    public void Goes_by_content_then_name(string name, string content, ImportFormat? expected) =>
        Assert.Equal(expected, FileKind.Detect(name, Encoding.UTF8.GetBytes(content)));
}
