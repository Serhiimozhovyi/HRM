using Hrm.Platform.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddHrmFiles(builder.Environment.EnvironmentName);
builder.Configuration.AddHrmKeyVault(builder.Environment);
builder.AddHrmLogging();
builder.Services.AddHrmWeb(builder.Configuration, builder.Environment);

var app = builder.Build();
app.UseHrmWeb();
app.Run();

public partial class Program;
