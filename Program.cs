using MoneyManagementBotApp; // Import namespace chính
using Microsoft.EntityFrameworkCore;
using MoneyManagementBotApp.Entities;

var builder = Host.CreateApplicationBuilder(args);

// Đăng ký Database (Bỏ dòng UseSnakeCaseNamingConvention đi vì bạn chưa cài)
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// Đăng ký Worker
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();