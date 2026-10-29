using LComp.Api.Services;
using LComp.Api.Services.Llm;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));
builder.Services.AddSingleton<IPassageStorage, FilePassageStorage>();

builder.Services.Configure<AudioOptions>(builder.Configuration.GetSection(AudioOptions.SectionName));
builder.Services.AddSingleton<Mp3ConversionQueue>();
builder.Services.AddHostedService<Mp3ConversionService>();

builder.Services.Configure<FoundryOptions>(builder.Configuration.GetSection(FoundryOptions.SectionName));
builder.Services.Configure<Dictionary<string, ModelRate>>(builder.Configuration.GetSection("Pricing"));
builder.Services.AddSingleton<ContentFiles>();
builder.Services.AddSingleton<FoundryChat>();
builder.Services.AddSingleton<Translator>();
builder.Services.AddSingleton<Paragraphizer>();
builder.Services.AddSingleton<Transcription>();

builder.Services.AddSingleton<PassageAnalyzer>();
builder.Services.AddSingleton<QuestionGenerator>();
builder.Services.AddSingleton<ItemValidator>();
builder.Services.AddSingleton<QuestionPipeline>();
builder.Services.AddSingleton<PassagePreparationQueue>();
builder.Services.AddHostedService<PassagePreparationService>();

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

// No CORS policy: the extension calls this API from its service worker and extension pages,
// which host_permissions already exempt from CORS.

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();
