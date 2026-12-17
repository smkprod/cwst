using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ClanWarTracker.Infrastructure.Persistence;

#nullable disable

namespace ClanWarTracker.Infrastructure.Migrations
{
    /// <summary>Отложенные рассылки владельца.</summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261217130000_AddScheduledBroadcasts")]
    public partial class AddScheduledBroadcasts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ScheduledBroadcasts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    Text = table.Column<string>(type: "TEXT", nullable: false),
                    ToDm = table.Column<bool>(type: "INTEGER", nullable: false),
                    ToChats = table.Column<bool>(type: "INTEGER", nullable: false),
                    PhotoIdsJson = table.Column<string>(type: "TEXT", nullable: true),
                    SendAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedByTelegramUserId = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    SentDm = table.Column<int>(type: "INTEGER", nullable: false),
                    SentChats = table.Column<int>(type: "INTEGER", nullable: false),
                    FailedDm = table.Column<int>(type: "INTEGER", nullable: false),
                    FailedChats = table.Column<int>(type: "INTEGER", nullable: false),
                    SentUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                },
                constraints: table => table.PrimaryKey("PK_ScheduledBroadcasts", x => x.Id));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "ScheduledBroadcasts");
    }
}
