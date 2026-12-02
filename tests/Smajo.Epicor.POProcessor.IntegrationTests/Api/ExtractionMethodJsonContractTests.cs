using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Documents.Serialization;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using MvcJsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// Contract lock: the JSON values of <see cref="ExtractionMethod"/> must stay exactly "PdfText" and "OCR",
/// independent of the C# member names. Uses the serializer settings registered by the running API host.
/// </summary>
public sealed class ExtractionMethodJsonContractTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public ExtractionMethodJsonContractTests(ApiFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<ExtractionMethod, string> ContractValues() => new()
    {
        { ExtractionMethod.PdfText, "PdfText" },
        { ExtractionMethod.Ocr, "OCR" },
    };

    [Theory]
    [MemberData(nameof(ContractValues))]
    public void ResponseSerializer_WritesAndReadsContractValue(ExtractionMethod method, string expectedJsonValue)
    {
        var options = _factory.Services.GetRequiredService<IOptions<MvcJsonOptions>>().Value.JsonSerializerOptions;

        var json = JsonSerializer.Serialize(method, options);

        Assert.Equal($"\"{expectedJsonValue}\"", json);
        Assert.Equal(method, JsonSerializer.Deserialize<ExtractionMethod>(json, options));
    }

    [Theory]
    [MemberData(nameof(ContractValues))]
    public void OpenApiSerializer_WritesContractValue(ExtractionMethod method, string expectedJsonValue)
    {
        var options = _factory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;

        Assert.Equal($"\"{expectedJsonValue}\"", JsonSerializer.Serialize(method, options));
    }

    [Theory]
    [MemberData(nameof(ContractValues))]
    public void PageResponse_SerialisesExtractionMethodProperty(ExtractionMethod method, string expectedJsonValue)
    {
        var options = _factory.Services.GetRequiredService<IOptions<MvcJsonOptions>>().Value.JsonSerializerOptions;
        var box = new PageBoxResponse(0, 0, 595, 842);
        var evidence = new PageContentEvidenceResponse(0, 0, 0, 0, 0, 0, 0, 0, 0, true, 0);
        var classification = new PageClassificationResponse(PageContentType.Empty, PageClassificationRule.NoContent, evidence);
        var ocr = new PageOcrResponse(PageOcrStatus.NotRequired, null, null, null, 0, 0, 0, null, 0);
        var page = new ExtractedPageResponse(1, 595, 842, 0, method, string.Empty, 0, [], box, box, classification, [], [method], ocr);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(page, options));

        Assert.Equal(expectedJsonValue, json.RootElement.GetProperty("extractionMethod").GetString());
        Assert.Equal(expectedJsonValue, json.RootElement.GetProperty("extractionMethods")[0].GetString());
    }

    [Theory]
    [MemberData(nameof(ContractValues))]
    public void WordResponse_SerialisesExtractionMethodProperty(ExtractionMethod method, string expectedJsonValue)
    {
        var options = _factory.Services.GetRequiredService<IOptions<MvcJsonOptions>>().Value.JsonSerializerOptions;
        var word = new ExtractedWordResponse("100", 1, 2, 3, 4, null, true, null, method, null);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(word, options));

        Assert.Equal(expectedJsonValue, json.RootElement.GetProperty("extractionMethod").GetString());
    }

    [Fact]
    public void PageOcrResponse_SerialisesStatusAndErrorCodeByName()
    {
        var options = _factory.Services.GetRequiredService<IOptions<MvcJsonOptions>>().Value.JsonSerializerOptions;
        var ocr = new PageOcrResponse(PageOcrStatus.Failed, OcrErrorCode.PageTooLarge, null, null, 0, 0, 0, null, 12.5);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ocr, options));

        Assert.Equal("Failed", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("PageTooLarge", json.RootElement.GetProperty("errorCode").GetString());
    }
}
