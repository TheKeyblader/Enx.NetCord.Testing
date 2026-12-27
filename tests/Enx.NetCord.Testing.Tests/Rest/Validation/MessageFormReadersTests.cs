using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Validation;

/// <summary>The message readers shared by the message routes, the interaction callback and, later, the webhook and follow-up routes (M2-03, M4-REST-02) (<see cref="MessageFormReaders"/>).</summary>
public sealed class MessageFormReadersTests
{
    private static JsonElement Root(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string Codes(FormErrors errors)
    {
        using var document = JsonDocument.Parse(DiscordError.InvalidFormBody(errors).ToJson());
        return document.RootElement.GetProperty("errors").GetRawText();
    }

    private static RestRequestBody Json(string json) => new(Encoding.UTF8.GetBytes(json), "application/json");

    private static RestRequestBody Multipart(params (string Name, string? FileName, string Content)[] parts)
    {
        var builder = new StringBuilder();
        foreach (var (name, fileName, content) in parts)
        {
            builder.Append("--b\r\nContent-Disposition: form-data; name=\"").Append(name).Append('"');
            if (fileName is not null)
            {
                builder.Append("; filename=\"").Append(fileName).Append('"');
            }

            builder.Append("\r\n\r\n").Append(content).Append("\r\n");
        }

        builder.Append("--b--\r\n");
        return new RestRequestBody(Encoding.UTF8.GetBytes(builder.ToString()), "multipart/form-data");
    }

    [Fact]
    public void TryReadBody_JsonObject_ReturnsTheDocumentWithoutFiles()
    {
        Assert.True(MessageFormReaders.TryReadBody(Json("""{"content":"hi"}"""), out var document, out var files, out var error));

        using (document)
        {
            Assert.Equal("hi", document.RootElement.GetProperty("content").GetString());
        }

        Assert.Empty(files);
        Assert.Null(error);
    }

    [Fact]
    public void TryReadBody_NoBody_IsInvalidJson()
    {
        Assert.False(MessageFormReaders.TryReadBody(null, out var document, out _, out var error));

        Assert.Null(document);
        Assert.Equal(50109, error.Code);
    }

    [Fact]
    public void TryReadBody_RootNotAnObject_IsAModelTypeConvert()
    {
        Assert.False(MessageFormReaders.TryReadBody(Json("[]"), out _, out _, out var error));

        Assert.Equal(50035, error.Code);
    }

    [Fact]
    public void TryReadBody_MultipartWithPayloadAndFiles_ReadsBothAndIgnoresOtherParts()
    {
        var body = Multipart(
            ("payload_json", null, """{"content":"hi"}"""),
            ("files[1]", "b.txt", "bb"),
            ("files[0]", "a.txt", "a"),
            ("other", null, "x")
        );

        Assert.True(MessageFormReaders.TryReadBody(body, out var document, out var files, out _));

        using (document)
        {
            Assert.Equal("hi", document.RootElement.GetProperty("content").GetString());
        }

        Assert.Equal([0, 1], files.Keys.Order());
        Assert.Equal(1, files[0].Length);
        Assert.Equal("b.txt", files[1].FileName);
    }

    [Fact]
    public void TryReadBody_MultipartWithoutPayload_IsAnEmptyObject()
    {
        Assert.True(MessageFormReaders.TryReadBody(Multipart(("files[0]", "a.txt", "a")), out var document, out var files, out _));

        using (document)
        {
            Assert.Empty(document.RootElement.EnumerateObject());
        }

        Assert.Single(files);
    }

    [Fact]
    public void ReadAllowedMentions_Absent_IsNullWithoutError()
    {
        var errors = new FormErrors();

        Assert.Null(MessageFormReaders.ReadAllowedMentions(Root("{}"), errors, rejectParseWithList: true));
        Assert.True(errors.IsEmpty);
    }

    [Fact]
    public void ReadAllowedMentions_ParseAndLists_ReadsEverything()
    {
        var errors = new FormErrors();

        var value = MessageFormReaders.ReadAllowedMentions(
            Root("""{"allowed_mentions":{"parse":["roles","everyone"],"users":["5","6"],"replied_user":true}}"""),
            errors,
            rejectParseWithList: true
        );

        Assert.True(errors.IsEmpty);
        Assert.NotNull(value);
        Assert.False(value.ParseUsers);
        Assert.True(value.ParseRoles);
        Assert.True(value.ParseEveryone);
        Assert.Equal([5UL, 6UL], value.Users);
        Assert.Empty(value.Roles);
        Assert.True(value.RepliedUser);
    }

    [Fact]
    public void ReadAllowedMentions_UnknownParseValue_IsAnEnumTypeCoerceAtItsIndex()
    {
        var errors = new FormErrors();

        MessageFormReaders.ReadAllowedMentions(
            Root("""{"allowed_mentions":{"parse":["users","nobody"]}}"""),
            errors,
            rejectParseWithList: false
        );

        using var document = JsonDocument.Parse(Codes(errors));
        var error = document.RootElement.GetProperty("allowed_mentions").GetProperty("parse").GetProperty("1").GetProperty("_errors")[0];
        Assert.Equal("ENUM_TYPE_COERCE", error.GetProperty("code").GetString());
        Assert.Equal("Value \"nobody\" is not a valid enum value.", error.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("""{"allowed_mentions":{"parse":["users"],"users":["5"]}}""", "users")]
    [InlineData("""{"allowed_mentions":{"parse":["roles"],"roles":["5"]}}""", "roles")]
    public void ReadAllowedMentions_ParseWithList_IsRefusedOnAllowedMentionsWhenAskedTo(string json, string kind)
    {
        var errors = new FormErrors();

        MessageFormReaders.ReadAllowedMentions(Root(json), errors, rejectParseWithList: true);

        using var document = JsonDocument.Parse(Codes(errors));
        var error = Assert.Single(document.RootElement.GetProperty("allowed_mentions").GetProperty("_errors").EnumerateArray());
        Assert.Equal("MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE", error.GetProperty("code").GetString());
        Assert.Equal($"parse:[\"{kind}\"] and {kind}: [ids...] are mutually exclusive.", error.GetProperty("message").GetString());
    }

    [Fact]
    public void ReadAllowedMentions_ParseWithList_IsAcceptedWhenNotAskedTo()
    {
        var errors = new FormErrors();

        var value = MessageFormReaders.ReadAllowedMentions(
            Root("""{"allowed_mentions":{"parse":["users"],"users":["5"]}}"""),
            errors,
            rejectParseWithList: false
        );

        Assert.True(errors.IsEmpty);
        Assert.NotNull(value);
        Assert.True(value.ParseUsers);
        Assert.Equal([5UL], value.Users);
    }

    private static IReadOnlyDictionary<int, MultipartPart> Files(params int[] indexes) =>
        indexes.ToDictionary(i => i, i => new MultipartPart($"files[{i}]", $"f{i}.txt", "text/plain", new byte[i + 1]));

    [Fact]
    public void ReadAttachmentMetadata_UploadedAndRetained_SplitsByFileIndex()
    {
        var errors = new FormErrors();

        var (metadata, retained) = MessageFormReaders.ReadAttachmentMetadata(
            Root("""{"attachments":[{"id":0,"filename":"new.txt","description":"d"},{"id":"123456789012"}]}"""),
            Files(0),
            errors,
            checkTitleLength: true,
            out var exceeded
        );

        Assert.True(errors.IsEmpty);
        Assert.False(exceeded);
        Assert.Equal(("new.txt", null, "d"), metadata[0]);
        Assert.Equal([new RetainedAttachment(123456789012UL, 1)], retained);
    }

    [Fact]
    public void ReadAttachmentMetadata_Absent_RetainsNothingKnown()
    {
        var (metadata, retained) = MessageFormReaders.ReadAttachmentMetadata(
            Root("{}"),
            Files(0),
            new FormErrors(),
            true,
            out var exceeded
        );

        Assert.Empty(metadata);
        Assert.Null(retained);
        Assert.False(exceeded);
    }

    [Fact]
    public void ReadAttachmentMetadata_MoreThanTenItems_IsExceeded()
    {
        var errors = new FormErrors();
        var items = string.Join(",", Enumerable.Range(0, 11).Select(i => $$"""{"id":"{{i + 100}}"}"""));

        var (_, retained) = MessageFormReaders.ReadAttachmentMetadata(
            Root($$"""{"attachments":[{{items}}]}"""),
            Files(),
            errors,
            true,
            out var exceeded
        );

        Assert.True(exceeded);
        Assert.Null(retained);
        Assert.Contains("BASE_TYPE_MAX_LENGTH", Codes(errors));
    }

    [Theory]
    [InlineData("""{"attachments":[1]}""", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"attachments":[{"filename":"x"}]}""", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"attachments":[{"id":"nope"}]}""", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"attachments":[{"id":"1","filename":""}]}""", "BASE_TYPE_BAD_LENGTH")]
    public void ReadAttachmentMetadata_InvalidItem_IsReportedAtItsIndex(string json, string code)
    {
        var errors = new FormErrors();

        MessageFormReaders.ReadAttachmentMetadata(Root(json), Files(), errors, true, out _);

        Assert.Contains(code, Codes(errors));
        Assert.Contains("\"attachments\":{\"0\"", Codes(errors).Replace(" ", string.Empty));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ReadAttachmentMetadata_LongTitle_IsBoundedOnlyWhenAskedTo(bool checkTitleLength, bool accepted)
    {
        var errors = new FormErrors();
        var title = new string('t', 1025);

        MessageFormReaders.ReadAttachmentMetadata(
            Root($$"""{"attachments":[{"id":"1","title":"{{title}}"}]}"""),
            Files(),
            errors,
            checkTitleLength,
            out _
        );

        Assert.Equal(accepted, errors.IsEmpty);
    }

    [Fact]
    public void ReadAttachmentMetadata_LongDescription_IsAlwaysBounded()
    {
        var errors = new FormErrors();
        var description = new string('d', 1025);

        MessageFormReaders.ReadAttachmentMetadata(
            Root($$"""{"attachments":[{"id":"1","description":"{{description}}"}]}"""),
            Files(),
            errors,
            checkTitleLength: false,
            out _
        );

        Assert.False(errors.IsEmpty);
    }

    [Fact]
    public void ReadFiles_InIndexOrder_UsesTheMetadataThenTheUploadedName()
    {
        var metadata = new Dictionary<int, (string?, string?, string?)> { [1] = ("renamed.txt", "t", "d") };

        var result = MessageFormReaders.ReadFiles(Files(1, 0), metadata, new FormErrors());

        Assert.Equal(["f0.txt", "renamed.txt"], result.Select(a => a.FileName));
        Assert.Equal([1L, 2L], result.Select(a => a.Size));
        Assert.Equal("text/plain", result[0].ContentType);
        Assert.Equal(("t", "d"), (result[1].Title, result[1].Description));
    }

    [Fact]
    public void ReadFiles_MoreThanTenFiles_IsALengthErrorAndNothingIsRead()
    {
        var errors = new FormErrors();

        var result = MessageFormReaders.ReadFiles(
            Files([.. Enumerable.Range(0, 11)]),
            new Dictionary<int, (string?, string?, string?)>(),
            errors
        );

        Assert.Empty(result);
        Assert.Contains("BASE_TYPE_MAX_LENGTH", Codes(errors));
    }

    [Fact]
    public void ReadNewAttachments_ArrayRefusedAndTooManyFiles_ReportsOnlyTheArray()
    {
        var errors = new FormErrors();
        var items = string.Join(",", Enumerable.Range(0, 11).Select(i => $$"""{"id":"{{i + 100}}"}"""));

        var result = MessageFormReaders.ReadNewAttachments(
            Root($$"""{"attachments":[{{items}}]}"""),
            Files([.. Enumerable.Range(0, 11)]),
            errors,
            out var retained
        );

        Assert.Empty(result);
        Assert.Null(retained);
        Assert.Equal(1, Codes(errors).Split("BASE_TYPE_MAX_LENGTH").Length - 1);
    }
}
