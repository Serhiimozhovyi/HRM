using Hrm.Public;

var builder = WebApplication.CreateBuilder(args);
PublicHost.ConfigureConfiguration(builder);
PublicHost.AddServices(builder);

var app = builder.Build();
PublicHost.Use(app);
app.Run();

public partial class Program;
