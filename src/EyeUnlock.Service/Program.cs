using EyeUnlock.Core.Storage;
using EyeUnlock.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// EyeUnlock.Service.exe            run as the Windows service (installed by scripts\install.ps1)
// EyeUnlock.Service.exe --console  run in a console window for troubleshooting (as an administrator).
//                                  It uses the same data folder, so stop the service first.

if (args.Contains("--console"))
    Console.WriteLine("Eye Unlock service running in the console. Note: secrets saved now can only be read by this same account.");

Security.LockDownDataFolder(AppPaths.DataDir);
Log.Info("Service starting from " + AppContext.BaseDirectory);

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "EyeUnlockSvc");
builder.Services.AddSingleton(new SecureStore(AppPaths.DataDir, new DpapiProtector()));
builder.Services.AddSingleton<ServiceState>();
builder.Services.AddSingleton<CameraAuthService>();
builder.Services.AddHostedService<ProviderPipeServer>();
builder.Services.AddHostedService<AdminPipeServer>();
builder.Services.AddHostedService<UserPipeServer>();
var host = builder.Build();
host.Services.GetRequiredService<CameraAuthService>().Warm();
host.Run();
Log.Info("Service stopped.");
return 0;
