using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Organizer.Application.Persistence;

public class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ApplicationName = typeof(ApplicationDbContextFactory).Assembly.GetName().Name
        });
        using var configuration = builder.Configuration;
        var connectionString = configuration.GetConnectionString("PhotolibOrganizerDb")
            ?? @"Server=.\SQLEXPRESS;Database=photo-organizer-db;Trusted_Connection=True;Trust Server Certificate=true;MultipleActiveResultSets=true";
        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
        optionsBuilder.UseSqlServer(connectionString);
        //optionsBuilder.UseSqlServer(@"Server=localhost,1433;Database=photo-organizer-db;User Id=sa;Password=P@ssw0rd;Trust Server Certificate=true;MultipleActiveResultSets=true;");
        return new ApplicationDbContext(optionsBuilder.Options);
    }
}