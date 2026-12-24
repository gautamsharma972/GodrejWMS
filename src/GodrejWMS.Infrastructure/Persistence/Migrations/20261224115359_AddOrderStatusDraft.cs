using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GodrejWMS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderStatusDraft : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InitiatedAt",
                table: "PulloutTransactions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InitiatedByUserId",
                table: "PulloutTransactions",
                type: "varchar(450)",
                maxLength: 450,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "InitiatedByUserName",
                table: "PulloutTransactions",
                type: "varchar(256)",
                maxLength: 256,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "PulloutTransactions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "UploadFingerprint",
                table: "PulloutTransactions",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MoveAppliedAt",
                table: "PulloutPicks",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MoveOverrideReason",
                table: "PulloutPicks",
                type: "varchar(250)",
                maxLength: 250,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InitiatedAt",
                table: "InwardTransactions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InitiatedByUserId",
                table: "InwardTransactions",
                type: "varchar(450)",
                maxLength: 450,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "InitiatedByUserName",
                table: "InwardTransactions",
                type: "varchar(256)",
                maxLength: 256,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "RowVersion",
                table: "InwardTransactions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "InwardTransactions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UnloadingCompletedAt",
                table: "InwardTransactions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UploadFingerprint",
                table: "InwardTransactions",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            // Schema-critical, not seed data (so outside INCLUDE_MIGRATION_SEED_DATA): every order that exists when the column is added
            // was created by the old upload, which already did its stock work - it must be Started from the very first moment, or a
            // user could reject it as a "draft" (no stock change) right after deployment. The duplicate-upload fingerprint moves to its
            // own column; UploadHash keeps meaning "posted on upload/initiate".
            migrationBuilder.Sql("UPDATE InwardTransactions SET Status = 1, UploadFingerprint = UploadHash;");
            migrationBuilder.Sql("UPDATE PulloutTransactions SET Status = 1, UploadFingerprint = UploadHash;");
            // A GRN whose every put-away is locked has had Unloading Completed (it can no longer be rejected).
            migrationBuilder.Sql(@"UPDATE InwardTransactions t SET t.UnloadingCompletedAt = COALESCE(t.UpdatedAt, t.CreatedAt)
                WHERE t.IsRejected = 0
                  AND EXISTS (SELECT 1 FROM InwardTransactionLines l JOIN InwardPutaways p ON p.InwardTransactionLineId = l.Id WHERE l.InwardTransactionId = t.Id)
                  AND NOT EXISTS (SELECT 1 FROM InwardTransactionLines l JOIN InwardPutaways p ON p.InwardTransactionLineId = l.Id
                                  WHERE l.InwardTransactionId = t.Id AND p.IsExcludedLocked = 0);");

            migrationBuilder.CreateIndex(
                name: "IX_PulloutTransactions_Status_WarehouseId",
                table: "PulloutTransactions",
                columns: new[] { "Status", "WarehouseId" });

            migrationBuilder.CreateIndex(
                name: "IX_PulloutTransactions_WarehouseId_UploadFingerprint",
                table: "PulloutTransactions",
                columns: new[] { "WarehouseId", "UploadFingerprint" });

            migrationBuilder.CreateIndex(
                name: "IX_InwardTransactions_Status_WarehouseId",
                table: "InwardTransactions",
                columns: new[] { "Status", "WarehouseId" });

            migrationBuilder.CreateIndex(
                name: "IX_InwardTransactions_WarehouseId_UploadFingerprint",
                table: "InwardTransactions",
                columns: new[] { "WarehouseId", "UploadFingerprint" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PulloutTransactions_Status_WarehouseId",
                table: "PulloutTransactions");

            migrationBuilder.DropIndex(
                name: "IX_PulloutTransactions_WarehouseId_UploadFingerprint",
                table: "PulloutTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InwardTransactions_Status_WarehouseId",
                table: "InwardTransactions");

            migrationBuilder.DropIndex(
                name: "IX_InwardTransactions_WarehouseId_UploadFingerprint",
                table: "InwardTransactions");

            migrationBuilder.DropColumn(
                name: "InitiatedAt",
                table: "PulloutTransactions");

            migrationBuilder.DropColumn(
                name: "InitiatedByUserId",
                table: "PulloutTransactions");

            migrationBuilder.DropColumn(
                name: "InitiatedByUserName",
                table: "PulloutTransactions");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "PulloutTransactions");

            migrationBuilder.DropColumn(
                name: "UploadFingerprint",
                table: "PulloutTransactions");

            migrationBuilder.DropColumn(
                name: "MoveAppliedAt",
                table: "PulloutPicks");

            migrationBuilder.DropColumn(
                name: "MoveOverrideReason",
                table: "PulloutPicks");

            migrationBuilder.DropColumn(
                name: "InitiatedAt",
                table: "InwardTransactions");

            migrationBuilder.DropColumn(
                name: "InitiatedByUserId",
                table: "InwardTransactions");

            migrationBuilder.DropColumn(
                name: "InitiatedByUserName",
                table: "InwardTransactions");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "InwardTransactions");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "InwardTransactions");

            migrationBuilder.DropColumn(
                name: "UnloadingCompletedAt",
                table: "InwardTransactions");

            migrationBuilder.DropColumn(
                name: "UploadFingerprint",
                table: "InwardTransactions");
        }
    }
}
