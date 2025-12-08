using MoneyManagementBotApp; 
using Microsoft.EntityFrameworkCore;
using MoneyManagementBotApp.Entities;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseMySql(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        ServerVersion.AutoDetect(builder.Configuration.GetConnectionString("DefaultConnection"))));

// Đăng ký Worker
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();