using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VirtoCommerce.CustomerActivity.Data.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CustomerActivityEvent",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EventId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<int>(type: "int", nullable: false),
                    OccurredDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReceivedDate = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    StoreId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    AnonymousId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    MemberId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    OrganizationId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    OperatorUserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    SessionKind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    SessionId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Subject = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                    Value = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    Properties = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Context = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerActivityEvent", x => x.Id)
                        .Annotation("SqlServer:Clustered", false);
                    table.CheckConstraint("CK_CustomerActivityEvent_Context_IsJson", "[Context] IS NULL OR ISJSON([Context]) = 1");
                    table.CheckConstraint("CK_CustomerActivityEvent_Properties_IsJson", "[Properties] IS NULL OR ISJSON([Properties]) = 1");
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerActivityEvent_Sequence",
                table: "CustomerActivityEvent",
                column: "Sequence",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerActivityEvent_Source_EventId",
                table: "CustomerActivityEvent",
                columns: new[] { "Source", "EventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerActivityEvent_StoreId_Name_OccurredDate",
                table: "CustomerActivityEvent",
                columns: new[] { "StoreId", "Name", "OccurredDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerActivityEvent_StoreId_OccurredDate",
                table: "CustomerActivityEvent",
                columns: new[] { "StoreId", "OccurredDate" })
                .Annotation("SqlServer:Clustered", true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerActivityEvent_StoreId_OrganizationId_Name_OccurredDate",
                table: "CustomerActivityEvent",
                columns: new[] { "StoreId", "OrganizationId", "Name", "OccurredDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomerActivityEvent");
        }
    }
}
