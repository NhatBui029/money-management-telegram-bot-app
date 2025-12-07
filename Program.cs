using MoneyManagementBotApp; // Import namespace chính
using Microsoft.EntityFrameworkCore;
using MoneyManagementBotApp.Entities;

var builder = Host.CreateApplicationBuilder(args);

// Đăng ký Database (Chuyển từ PostgreSQL sang MySQL)
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseMySql(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        ServerVersion.AutoDetect(builder.Configuration.GetConnectionString("DefaultConnection"))));

// Đăng ký Worker
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();