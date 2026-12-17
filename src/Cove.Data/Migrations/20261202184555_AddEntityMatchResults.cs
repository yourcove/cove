using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Cove.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEntityMatchResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "entity_match_rejections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PerformerId = table.Column<int>(type: "integer", nullable: true),
                    StudioId = table.Column<int>(type: "integer", nullable: true),
                    TagId = table.Column<int>(type: "integer", nullable: true),
                    Endpoint = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    RemoteId = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_entity_match_rejections", x => x.Id);
                    table.CheckConstraint("CK_entity_match_rejections_one_entity", "num_nonnulls(\"PerformerId\", \"StudioId\", \"TagId\") = 1");
                    table.ForeignKey(
                        name: "FK_entity_match_rejections_performers_PerformerId",
                        column: x => x.PerformerId,
                        principalTable: "performers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_entity_match_rejections_studios_StudioId",
                        column: x => x.StudioId,
                        principalTable: "studios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_entity_match_rejections_tags_TagId",
                        column: x => x.TagId,
                        principalTable: "tags",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "entity_match_results",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PerformerId = table.Column<int>(type: "integer", nullable: true),
                    StudioId = table.Column<int>(type: "integer", nullable: true),
                    TagId = table.Column<int>(type: "integer", nullable: true),
                    RunId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    EvaluatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BestConfidence = table.Column<double>(type: "double precision", nullable: true),
                    Threshold = table.Column<double>(type: "double precision", nullable: false),
                    CandidatesJson = table.Column<string>(type: "text", nullable: false),
                    AppliedSource = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    AppliedRemoteId = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Error = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_entity_match_results", x => x.Id);
                    table.CheckConstraint("CK_entity_match_results_one_entity", "num_nonnulls(\"PerformerId\", \"StudioId\", \"TagId\") = 1");
                    table.ForeignKey(
                        name: "FK_entity_match_results_performers_PerformerId",
                        column: x => x.PerformerId,
                        principalTable: "performers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_entity_match_results_studios_StudioId",
                        column: x => x.StudioId,
                        principalTable: "studios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_entity_match_results_tags_TagId",
                        column: x => x.TagId,
                        principalTable: "tags",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_entity_match_rejections_PerformerId_Endpoint_RemoteId",
                table: "entity_match_rejections",
                columns: new[] { "PerformerId", "Endpoint", "RemoteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_entity_match_rejections_StudioId_Endpoint_RemoteId",
                table: "entity_match_rejections",
                columns: new[] { "StudioId", "Endpoint", "RemoteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_entity_match_rejections_TagId_Endpoint_RemoteId",
                table: "entity_match_rejections",
                columns: new[] { "TagId", "Endpoint", "RemoteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_entity_match_results_Outcome_BestConfidence",
                table: "entity_match_results",
                columns: new[] { "Outcome", "BestConfidence" });

            migrationBuilder.CreateIndex(
                name: "IX_entity_match_results_PerformerId",
                table: "entity_match_results",
                column: "PerformerId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_entity_match_results_RunId",
                table: "entity_match_results",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_entity_match_results_StudioId",
                table: "entity_match_results",
                column: "StudioId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_entity_match_results_TagId",
                table: "entity_match_results",
                column: "TagId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "entity_match_rejections");

            migrationBuilder.DropTable(
                name: "entity_match_results");
        }
    }
}
