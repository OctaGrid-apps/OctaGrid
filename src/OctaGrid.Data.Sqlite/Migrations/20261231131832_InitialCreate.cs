using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OctaGrid.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261231131832_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OutboxMessages",
            columns: table => new
            {
                Sequence = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                EventId = table.Column<Guid>(type: "TEXT", nullable: false),
                Type = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Payload = table.Column<string>(type: "TEXT", nullable: false),
                OccurredAt = table.Column<long>(type: "INTEGER", nullable: false),
                ProcessedAt = table.Column<long>(type: "INTEGER", nullable: true),
                Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                LastError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OutboxMessages", x => x.Sequence);
            });

        migrationBuilder.CreateTable(
            name: "PrintPictures",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                SourceSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                ContentType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Width = table.Column<int>(type: "INTEGER", nullable: false),
                Height = table.Column<int>(type: "INTEGER", nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                LastTakenAt = table.Column<long>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PrintPictures", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Users",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Email = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Users", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Workspaces",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Workspaces", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ExternalLogins",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                Issuer = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                Subject = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ExternalLogins", x => x.Id);
                table.ForeignKey(
                    name: "FK_ExternalLogins_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Agents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                TokenPrefix = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Agents", x => x.Id);
                table.ForeignKey(
                    name: "FK_Agents_Workspaces_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspaces",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Libraries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Libraries", x => x.Id);
                table.ForeignKey(
                    name: "FK_Libraries_Workspaces_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspaces",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Places",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Places", x => x.Id);
                table.ForeignKey(
                    name: "FK_Places_Workspaces_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspaces",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "WorkspaceMembers",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                Role = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                JoinedAt = table.Column<long>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkspaceMembers", x => x.Id);
                table.ForeignKey(
                    name: "FK_WorkspaceMembers_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_WorkspaceMembers_Workspaces_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspaces",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "AgentStatus",
            columns: table => new
            {
                AgentId = table.Column<Guid>(type: "TEXT", nullable: false),
                State = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                ActivatedAt = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgentStatus", x => x.AgentId);
                table.ForeignKey(
                    name: "FK_AgentStatus_Agents_AgentId",
                    column: x => x.AgentId,
                    principalTable: "Agents",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Printers",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                AgentId = table.Column<Guid>(type: "TEXT", nullable: true),
                ReportedModel = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                ConnectorId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Settings = table.Column<string>(type: "TEXT", nullable: false),
                ProtectedSecrets = table.Column<string>(type: "TEXT", nullable: true),
                ActionCustomizations = table.Column<string>(type: "TEXT", nullable: false),
                ActionOrder = table.Column<string>(type: "TEXT", nullable: false),
                HiddenActionIds = table.Column<string>(type: "TEXT", nullable: false),
                PinnedActionIds = table.Column<string>(type: "TEXT", nullable: false),
                UnpinnedActionIds = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Printers", x => x.Id);
                table.ForeignKey(
                    name: "FK_Printers_Agents_AgentId",
                    column: x => x.AgentId,
                    principalTable: "Agents",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_Printers_Workspaces_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspaces",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "LibraryFolders",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                LibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                ParentId = table.Column<Guid>(type: "TEXT", nullable: true),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LibraryFolders", x => x.Id);
                table.ForeignKey(
                    name: "FK_LibraryFolders_Libraries_LibraryId",
                    column: x => x.LibraryId,
                    principalTable: "Libraries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_LibraryFolders_LibraryFolders_ParentId",
                    column: x => x.ParentId,
                    principalTable: "LibraryFolders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "PlaceRows",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                PlaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                Order = table.Column<int>(type: "INTEGER", nullable: false),
                Positions = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlaceRows", x => x.Id);
                table.ForeignKey(
                    name: "FK_PlaceRows_Places_PlaceId",
                    column: x => x.PlaceId,
                    principalTable: "Places",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PrinterStatus",
            columns: table => new
            {
                PrinterId = table.Column<Guid>(type: "TEXT", nullable: false),
                State = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                ObservedAt = table.Column<long>(type: "INTEGER", nullable: true),
                LastSeenAt = table.Column<long>(type: "INTEGER", nullable: true),
                HasMissingActions = table.Column<bool>(type: "INTEGER", nullable: false),
                MissingActions = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PrinterStatus", x => x.PrinterId);
                table.ForeignKey(
                    name: "FK_PrinterStatus_Printers_PrinterId",
                    column: x => x.PrinterId,
                    principalTable: "Printers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PrinterUserActions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Description = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                Icon = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Color = table.Column<string>(type: "TEXT", maxLength: 6, nullable: true),
                Gcode = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                Danger = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                AvailableStates = table.Column<string>(type: "TEXT", nullable: false),
                Parameters = table.Column<string>(type: "TEXT", nullable: false),
                ChoiceValues = table.Column<string>(type: "TEXT", nullable: false),
                PrinterId = table.Column<Guid>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PrinterUserActions", x => x.Id);
                table.ForeignKey(
                    name: "FK_PrinterUserActions_Printers_PrinterId",
                    column: x => x.PrinterId,
                    principalTable: "Printers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "LibraryFiles",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                FolderId = table.Column<Guid>(type: "TEXT", nullable: false),
                AddedByUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                NormalizedName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                MaterialType = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                NozzleDiameter = table.Column<double>(type: "REAL", nullable: true),
                EstimatedTimeSeconds = table.Column<double>(type: "REAL", nullable: true),
                FilamentWeightGrams = table.Column<double>(type: "REAL", nullable: true),
                Plates = table.Column<string>(type: "TEXT", nullable: false),
                ThumbnailContentType = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LibraryFiles", x => x.Id);
                table.ForeignKey(
                    name: "FK_LibraryFiles_LibraryFolders_FolderId",
                    column: x => x.FolderId,
                    principalTable: "LibraryFolders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "PlacedPrinters",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                PlaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                RowId = table.Column<Guid>(type: "TEXT", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                PrinterId = table.Column<Guid>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlacedPrinters", x => x.Id);
                table.ForeignKey(
                    name: "FK_PlacedPrinters_PlaceRows_RowId",
                    column: x => x.RowId,
                    principalTable: "PlaceRows",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PlacedPrinters_Places_PlaceId",
                    column: x => x.PlaceId,
                    principalTable: "Places",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PlacedPrinters_Printers_PrinterId",
                    column: x => x.PrinterId,
                    principalTable: "Printers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "LibraryFileCopies",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                PrinterId = table.Column<Guid>(type: "TEXT", nullable: false),
                FileName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                LibraryFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                SentAt = table.Column<long>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LibraryFileCopies", x => x.Id);
                table.ForeignKey(
                    name: "FK_LibraryFileCopies_LibraryFiles_LibraryFileId",
                    column: x => x.LibraryFileId,
                    principalTable: "LibraryFiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_LibraryFileCopies_Printers_PrinterId",
                    column: x => x.PrinterId,
                    principalTable: "Printers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PrintJobs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                PrinterId = table.Column<Guid>(type: "TEXT", nullable: true),
                PrinterName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                FileName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                StartedAt = table.Column<long>(type: "INTEGER", nullable: false),
                StartObserved = table.Column<bool>(type: "INTEGER", nullable: false),
                StartedAtFromElapsed = table.Column<bool>(type: "INTEGER", nullable: false),
                EndedAt = table.Column<long>(type: "INTEGER", nullable: true),
                EndObserved = table.Column<bool>(type: "INTEGER", nullable: true),
                Outcome = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                PausedFor = table.Column<long>(type: "INTEGER", nullable: false),
                PausedSince = table.Column<long>(type: "INTEGER", nullable: true),
                PictureId = table.Column<Guid>(type: "TEXT", nullable: true),
                Progress = table.Column<double>(type: "REAL", nullable: true),
                CurrentLayer = table.Column<int>(type: "INTEGER", nullable: true),
                LayersCount = table.Column<int>(type: "INTEGER", nullable: true),
                FilamentUsedMm = table.Column<double>(type: "REAL", nullable: true),
                FailureMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                StartedByOctaGrid = table.Column<bool>(type: "INTEGER", nullable: false),
                StartedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                StartedPlate = table.Column<int>(type: "INTEGER", nullable: true),
                StartOptions = table.Column<string>(type: "TEXT", nullable: false),
                LibraryFileId = table.Column<Guid>(type: "TEXT", nullable: true),
                LibraryFileSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                LibraryFileSize = table.Column<long>(type: "INTEGER", nullable: true),
                FileDetailsRecorded = table.Column<bool>(type: "INTEGER", nullable: false),
                PrinterFileName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                FileSize = table.Column<long>(type: "INTEGER", nullable: true),
                FileModifiedAt = table.Column<long>(type: "INTEGER", nullable: true),
                PlannedDuration = table.Column<long>(type: "INTEGER", nullable: true),
                PlannedFilamentGrams = table.Column<double>(type: "REAL", nullable: true),
                PlannedFilamentMm = table.Column<double>(type: "REAL", nullable: true),
                MaterialType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                FilamentUsedGrams = table.Column<double>(type: "REAL", nullable: true),
                FilamentUsedEstimated = table.Column<bool>(type: "INTEGER", nullable: true),
                Colors = table.Column<string>(type: "TEXT", maxLength: 112, nullable: true),
                PrintDuration = table.Column<long>(type: "INTEGER", nullable: true),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PrintJobs", x => x.Id);
                table.ForeignKey(
                    name: "FK_PrintJobs_LibraryFiles_LibraryFileId",
                    column: x => x.LibraryFileId,
                    principalTable: "LibraryFiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_PrintJobs_PrintPictures_PictureId",
                    column: x => x.PictureId,
                    principalTable: "PrintPictures",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_PrintJobs_Printers_PrinterId",
                    column: x => x.PrinterId,
                    principalTable: "Printers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "PrintStarts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                PrinterId = table.Column<Guid>(type: "TEXT", nullable: false),
                FileName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                Plate = table.Column<int>(type: "INTEGER", nullable: true),
                Options = table.Column<string>(type: "TEXT", nullable: false),
                LibraryFileId = table.Column<Guid>(type: "TEXT", nullable: true),
                LibraryFileSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                LibraryFileSize = table.Column<long>(type: "INTEGER", nullable: true),
                UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                RequestedAt = table.Column<long>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PrintStarts", x => x.Id);
                table.ForeignKey(
                    name: "FK_PrintStarts_LibraryFiles_LibraryFileId",
                    column: x => x.LibraryFileId,
                    principalTable: "LibraryFiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_PrintStarts_Printers_PrinterId",
                    column: x => x.PrinterId,
                    principalTable: "Printers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Agents_TokenPrefix",
            table: "Agents",
            column: "TokenPrefix");

        migrationBuilder.CreateIndex(
            name: "IX_Agents_WorkspaceId",
            table: "Agents",
            column: "WorkspaceId");

        migrationBuilder.CreateIndex(
            name: "IX_ExternalLogins_Issuer_Subject",
            table: "ExternalLogins",
            columns: new[] { "Issuer", "Subject" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ExternalLogins_UserId",
            table: "ExternalLogins",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_Libraries_WorkspaceId",
            table: "Libraries",
            column: "WorkspaceId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_LibraryFileCopies_LibraryFileId",
            table: "LibraryFileCopies",
            column: "LibraryFileId");

        migrationBuilder.CreateIndex(
            name: "IX_LibraryFileCopies_PrinterId_FileName",
            table: "LibraryFileCopies",
            columns: new[] { "PrinterId", "FileName" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_LibraryFiles_FolderId_NormalizedName",
            table: "LibraryFiles",
            columns: new[] { "FolderId", "NormalizedName" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_LibraryFiles_WorkspaceId",
            table: "LibraryFiles",
            column: "WorkspaceId");

        migrationBuilder.CreateIndex(
            name: "IX_LibraryFolders_LibraryId",
            table: "LibraryFolders",
            column: "LibraryId");

        migrationBuilder.CreateIndex(
            name: "IX_LibraryFolders_ParentId_NormalizedName",
            table: "LibraryFolders",
            columns: new[] { "ParentId", "NormalizedName" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_EventId",
            table: "OutboxMessages",
            column: "EventId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_OutboxMessages_ProcessedAt",
            table: "OutboxMessages",
            column: "ProcessedAt");

        migrationBuilder.CreateIndex(
            name: "IX_PlacedPrinters_PlaceId",
            table: "PlacedPrinters",
            column: "PlaceId");

        migrationBuilder.CreateIndex(
            name: "IX_PlacedPrinters_PrinterId",
            table: "PlacedPrinters",
            column: "PrinterId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PlacedPrinters_RowId_Position",
            table: "PlacedPrinters",
            columns: new[] { "RowId", "Position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PlaceRows_PlaceId",
            table: "PlaceRows",
            column: "PlaceId");

        migrationBuilder.CreateIndex(
            name: "IX_Places_WorkspaceId_NormalizedName",
            table: "Places",
            columns: new[] { "WorkspaceId", "NormalizedName" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Printers_AgentId",
            table: "Printers",
            column: "AgentId");

        migrationBuilder.CreateIndex(
            name: "IX_Printers_WorkspaceId",
            table: "Printers",
            column: "WorkspaceId");

        migrationBuilder.CreateIndex(
            name: "IX_PrinterUserActions_PrinterId",
            table: "PrinterUserActions",
            column: "PrinterId");

        migrationBuilder.CreateIndex(
            name: "IX_PrintJobs_LibraryFileId",
            table: "PrintJobs",
            column: "LibraryFileId");

        migrationBuilder.CreateIndex(
            name: "IX_PrintJobs_PictureId",
            table: "PrintJobs",
            column: "PictureId");

        migrationBuilder.CreateIndex(
            name: "IX_PrintJobs_PrinterId_Outcome",
            table: "PrintJobs",
            columns: new[] { "PrinterId", "Outcome" });

        migrationBuilder.CreateIndex(
            name: "IX_PrintJobs_RunningPerPrinter",
            table: "PrintJobs",
            column: "PrinterId",
            unique: true,
            filter: "\"Outcome\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_PrintJobs_WorkspaceId",
            table: "PrintJobs",
            column: "WorkspaceId");

        migrationBuilder.CreateIndex(
            name: "IX_PrintPictures_WorkspaceId_SourceSha256",
            table: "PrintPictures",
            columns: new[] { "WorkspaceId", "SourceSha256" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PrintStarts_LibraryFileId",
            table: "PrintStarts",
            column: "LibraryFileId");

        migrationBuilder.CreateIndex(
            name: "IX_PrintStarts_PrinterId",
            table: "PrintStarts",
            column: "PrinterId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_WorkspaceMembers_UserId",
            table: "WorkspaceMembers",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_WorkspaceMembers_WorkspaceId_UserId",
            table: "WorkspaceMembers",
            columns: new[] { "WorkspaceId", "UserId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AgentStatus");

        migrationBuilder.DropTable(
            name: "ExternalLogins");

        migrationBuilder.DropTable(
            name: "LibraryFileCopies");

        migrationBuilder.DropTable(
            name: "OutboxMessages");

        migrationBuilder.DropTable(
            name: "PlacedPrinters");

        migrationBuilder.DropTable(
            name: "PrinterStatus");

        migrationBuilder.DropTable(
            name: "PrinterUserActions");

        migrationBuilder.DropTable(
            name: "PrintJobs");

        migrationBuilder.DropTable(
            name: "PrintStarts");

        migrationBuilder.DropTable(
            name: "WorkspaceMembers");

        migrationBuilder.DropTable(
            name: "PlaceRows");

        migrationBuilder.DropTable(
            name: "PrintPictures");

        migrationBuilder.DropTable(
            name: "LibraryFiles");

        migrationBuilder.DropTable(
            name: "Printers");

        migrationBuilder.DropTable(
            name: "Users");

        migrationBuilder.DropTable(
            name: "Places");

        migrationBuilder.DropTable(
            name: "LibraryFolders");

        migrationBuilder.DropTable(
            name: "Agents");

        migrationBuilder.DropTable(
            name: "Libraries");

        migrationBuilder.DropTable(
            name: "Workspaces");
    }
}
