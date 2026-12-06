using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ClanWarTracker.Infrastructure.Persistence;

#nullable disable

namespace ClanWarTracker.Infrastructure.Migrations
{
    /// <summary>Отдельная тема для отметок на КВ (/pingtopic).</summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261206120000_AddClanPingThread")]
    public partial class AddClanPingThread : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AddColumn<int>(name: "PingThreadId", table: "Clans", type: "INTEGER", nullable: true);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropColumn(name: "PingThreadId", table: "Clans");
    }
}
