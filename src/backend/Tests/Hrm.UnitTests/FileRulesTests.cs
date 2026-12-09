using System.Text;
using Hrm.Modules.Files.Application;
using Shouldly;

namespace Hrm.UnitTests;

public class FileRulesTests
{
    [Theory]
    [InlineData("pdf", "%PDF-1.7")]
    [InlineData("doc", "\u00D0\u00CF\u0011\u00E0")]
    [InlineData("rtf", "{\\rtf1\\ansi")]
    public void Matching_text_signatures_are_accepted(string extension, string head)
    {
        var bytes = extension == "doc" ? new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1 } : Encoding.ASCII.GetBytes(head);

        FileRules.MatchesSignature(extension, bytes).ShouldBeTrue();
    }

    [Theory]
    [InlineData("png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D })]
    [InlineData("jpg", new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 })]
    [InlineData("docx", new byte[] { 0x50, 0x4B, 0x03, 0x04 })]
    [InlineData("odt", new byte[] { 0x50, 0x4B, 0x03, 0x04 })]
    public void Matching_binary_signatures_are_accepted(string extension, byte[] head) =>
        FileRules.MatchesSignature(extension, head).ShouldBeTrue();

    [Theory]
    [InlineData("pdf", "MZ-executable")]
    [InlineData("png", "%PDF-1.7")]
    [InlineData("exe", "MZ")]
    public void Content_that_does_not_match_the_extension_is_rejected(string extension, string head) =>
        FileRules.MatchesSignature(extension, Encoding.ASCII.GetBytes(head)).ShouldBeFalse();

    [Fact]
    public void Allowed_extensions_are_parsed_and_content_type_is_canonical()
    {
        var allowed = FileRules.ParseAllowed("PDF, .docx;jpg");

        allowed.ShouldBe(["pdf", "docx", "jpg", "jpeg"], ignoreOrder: true);
        FileRules.ContentTypeFor("pdf").ShouldBe("application/pdf");
        FileRules.ContentTypeFor("exe").ShouldBeNull();
        FileRules.ExtensionOf("Резюме.Final.PDF").ShouldBe("pdf");
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:\\temp\\cv.pdf", "cv.pdf")]
    [InlineData("  ", "file")]
    [InlineData("a\u0000b.pdf", "ab.pdf")]
    public void File_name_is_reduced_to_a_safe_name(string input, string expected) =>
        FileRules.SafeName(input).ShouldBe(expected);

    private static MemoryStream Zip(params string[] entries)
    {
        var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            foreach (var entry in entries) zip.CreateEntry(entry);
        ms.Position = 0;
        return ms;
    }

    [Theory]
    [InlineData("docx", "[Content_Types].xml", true)]
    [InlineData("docx", "mimetype", false)]
    [InlineData("odt", "mimetype", true)]
    [InlineData("odt", "[Content_Types].xml", false)]
    [InlineData("pdf", "anything", true)]
    public void Zip_containers_need_the_format_marker(string extension, string entry, bool expected) =>
        FileRules.ContainerIsValid(extension, Zip(entry)).ShouldBe(expected);

    [Fact]
    public void Non_zip_bytes_are_not_a_valid_docx() =>
        FileRules.ContainerIsValid("docx", new MemoryStream([0x50, 0x4B, 0x03, 0x04, 0x00, 0x01])).ShouldBeFalse();
}
