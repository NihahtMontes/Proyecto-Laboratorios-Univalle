using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Proyecto_Laboratorios_Univalle.Models;
using Proyecto_Laboratorios_Univalle.Models.Enums;
using Proyecto_Laboratorios_Univalle.Models.Interfaces;
using Proyecto_Laboratorios_Univalle.Services;
using Proyecto_Laboratorios_Univalle.Helpers;

namespace Proyecto_Laboratorios_Univalle.Data
{
    public class ApplicationDbContext : IdentityDbContext<User, IdentityRole<int>, int>
    {
        private readonly ICurrentUserService _currentUserService;

        // EquipmentStateHistory.Reason es nvarchar(500): el motivo del incidente L-5 se recorta a ese tope.
        private const int EquipmentStateReasonMaxLength = 500;

        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options, ICurrentUserService currentUserService)
          : base(options)
        {
            _currentUserService = currentUserService;
        }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            ChangeTracker.DetectChanges();
            SynchronizeLocationResolutionStatuses();
            await SynchronizePrimaryMaintenanceParticipantsAsync(cancellationToken);
            await SynchronizeNormalizedHistoricalRelationsAsync(cancellationToken);

            var userId = _currentUserService.UserId;
            var now = DateTime.UtcNow;

            foreach (var entry in ChangeTracker.Entries<IAuditable>())
            {
                if (entry.State == EntityState.Added)
                {
                    if (userId.HasValue && userId.Value > 0)
                    {
                        entry.Entity.CreatedById = userId;
                    }
                    else
                    {
                        entry.Entity.CreatedById = null;
                    }
                    entry.Entity.CreatedDate = now;
                }
                else if (entry.State == EntityState.Modified)
                {
                    entry.Property(x => x.CreatedDate).IsModified = false;
                    entry.Property(x => x.CreatedById).IsModified = false;

                    if (userId.HasValue && userId.Value > 0)
                    {
                        entry.Entity.ModifiedById = userId;
                    }
                    else
                    {
                        entry.Entity.ModifiedById = null;
                    }
                    entry.Entity.LastModifiedDate = now;
                }
            }

            var newL5Incidents = ChangeTracker.Entries<L5Incident>()
                .Where(e => e.State == EntityState.Added)
                .Select(e => e.Entity)
                .ToList();

            // Stock por horario: la rotura/pérdida de un artículo reutilizable (sin unidad física) es lo único que
            // reduce su existencia. Se descuenta del laboratorio desde el que salió ese artículo: el origen de cada
            // ítem de la salida (o el de la salida si el ítem no lo indica). Si el artículo salió de varios
            // orígenes, se reparte empezando por el que entregó más; sin salida se usa el Economato. Nunca baja de 0.
            // La entrega/devolución L-3 no toca la existencia.
            foreach (var incident in newL5Incidents.Where(i => i.EquipmentUnitId == null && i.ArticleId != null && i.AffectedQuantity > 0))
            {
                var deliveredByOrigin = incident.PlanningId is int planningId
                    ? (await DepartureItems.AsNoTracking()
                        .Where(i => i.ArticleId == incident.ArticleId
                            && i.Departure!.PlanningId == planningId
                            && i.Departure.Status != Proyecto_Laboratorios_Univalle.Models.Enums.LoanStatus.Cancelled)
                        .Select(i => new { Origin = i.OriginLaboratoryId ?? i.Departure!.OriginLaboratoryId, i.Quantity })
                        .ToListAsync(cancellationToken))
                        .Where(x => x.Origin != null)
                        .GroupBy(x => x.Origin!.Value)
                        .Select(g => (LabId: g.Key, Delivered: g.Sum(x => x.Quantity ?? 0m)))
                        .OrderByDescending(x => x.Delivered).ThenBy(x => x.LabId)
                        .ToList()
                    : [];
                if (deliveredByOrigin.Count == 0)
                {
                    var economatoId = await Laboratories.AsNoTracking()
                        .Where(l => l.Code == "ECONO").Select(l => (int?)l.Id).FirstOrDefaultAsync(cancellationToken);
                    if (economatoId is not int econo) continue;
                    deliveredByOrigin.Add((econo, incident.AffectedQuantity));
                }

                decimal remaining = incident.AffectedQuantity;
                var shares = new List<(int LabId, decimal Quantity)>();
                foreach (var (labId, delivered) in deliveredByOrigin)
                {
                    if (remaining <= 0) break;
                    var take = Math.Min(remaining, delivered);
                    if (take > 0) shares.Add((labId, take));
                    remaining -= take;
                }
                // Si se reporta más de lo entregado, el excedente va al origen principal.
                if (remaining > 0) shares.Add((deliveredByOrigin[0].LabId, remaining));

                foreach (var (labId, quantity) in shares)
                {
                    var stock = ArticleStocks.Local.FirstOrDefault(s => s.LaboratoryId == labId && s.ArticleId == incident.ArticleId)
                        ?? await ArticleStocks.AsTracking()
                            .FirstOrDefaultAsync(s => s.LaboratoryId == labId && s.ArticleId == incident.ArticleId, cancellationToken);
                    if (stock == null) continue;
                    stock.AvailableQuantity = Math.Max(0, stock.AvailableQuantity - quantity);
                    stock.UpdatedOn = BoliviaTime.Now;
                }
            }

            // Varias incidencias de la misma unidad en un mismo guardado abren un solo historial.
            var processedUnits = new HashSet<int>();
            foreach(var incident in newL5Incidents)
            {
                // Los incidentes de artículos (sin unidad física) no cambian el estado de ningún equipo.
                if (incident.EquipmentUnitId is not int unitId || !processedUnits.Add(unitId))
                    continue;

                // Un solo historial abierto por unidad: cerrar el vigente y alinear el estado actual.
                var openHistories = await EquipmentStateHistories.AsTracking()
                    .Where(h => h.EquipmentUnitId == unitId && h.EndDate == null)
                    .ToListAsync(cancellationToken);
                foreach (var open in openHistories)
                    open.EndDate = now;

                var unit = await EquipmentUnits.AsTracking()
                    .FirstOrDefaultAsync(u => u.Id == unitId, cancellationToken);
                if (unit != null)
                    unit.CurrentStatus = Proyecto_Laboratorios_Univalle.Models.Enums.EquipmentStatus.Broken;

                EquipmentStateHistories.Add(new EquipmentStateHistory
                {
                    EquipmentUnitId = unitId,
                    StartDate = now,
                    // DamageDescription admite 2000: se recorta para no superar el nvarchar(500) de Reason.
                    Reason = TrimReason($"INCIDENTE L5 REGISTRADO: {incident.IncidentType} - {incident.DamageDescription}. Estado: {incident.RepositionStatus}"),
                    Status = Proyecto_Laboratorios_Univalle.Models.Enums.EquipmentStatus.Broken,
                    CreatedDate = now,
                    CreatedById = userId
                });
            }

            return await base.SaveChangesAsync(cancellationToken);
        }

        /// <summary>Corta el motivo al tope de la columna (497 + "..."), evitando DbUpdateException por longitud.</summary>
        private static string? TrimReason(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return null;
            return reason.Length <= EquipmentStateReasonMaxLength
                ? reason
                : reason[..(EquipmentStateReasonMaxLength - 3)] + "...";
        }

        private void SynchronizeLocationResolutionStatuses()
        {
            foreach (var entry in ChangeTracker.Entries<EquipmentUnit>()
                .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
            {
                entry.Entity.LocationResolutionStatus = entry.Entity.LaboratoryId.HasValue
                    ? LocationResolutionStatus.Confirmed
                    : LocationResolutionStatus.Pending;
            }

            foreach (var entry in ChangeTracker.Entries<Request>()
                .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
            {
                entry.Entity.LocationResolutionStatus = entry.Entity.LaboratoryId.HasValue
                    ? LocationResolutionStatus.Confirmed
                    : LocationResolutionStatus.Pending;
            }
        }

        private async Task SynchronizePrimaryMaintenanceParticipantsAsync(CancellationToken cancellationToken)
        {
            var maintenanceEntries = ChangeTracker.Entries<Maintenance>()
                .Where(entry => entry.State == EntityState.Added
                    || (entry.State == EntityState.Modified
                        && entry.Property(m => m.TechnicianId).IsModified))
                .ToList();

            foreach (var entry in maintenanceEntries)
            {
                var maintenance = entry.Entity;
                if (entry.State == EntityState.Added)
                {
                    if (maintenance.TechnicianId.HasValue)
                    {
                        maintenance.Participants.Add(new MaintenanceParticipant
                        {
                            PersonId = maintenance.TechnicianId.Value,
                            Role = MaintenanceParticipantRole.Technician,
                            IsPrimary = true,
                            IsActive = true,
                            AssignedAt = DateTime.UtcNow
                        });
                    }

                    continue;
                }

                var activePrimaryParticipants = await MaintenanceParticipants
                    .IgnoreQueryFilters()
                    .AsTracking()
                    .Where(participant => participant.MaintenanceId == maintenance.Id
                        && participant.IsActive
                        && participant.IsPrimary)
                    .ToListAsync(cancellationToken);

                if (maintenance.TechnicianId.HasValue
                    && activePrimaryParticipants.Count == 1
                    && activePrimaryParticipants[0].PersonId == maintenance.TechnicianId.Value)
                {
                    continue;
                }

                var now = DateTime.UtcNow;
                foreach (var participant in activePrimaryParticipants)
                {
                    participant.IsPrimary = false;
                    participant.IsActive = false;
                    participant.UnassignedAt = now;
                }

                if (maintenance.TechnicianId.HasValue)
                {
                    MaintenanceParticipants.Add(new MaintenanceParticipant
                    {
                        MaintenanceId = maintenance.Id,
                        PersonId = maintenance.TechnicianId.Value,
                        Role = MaintenanceParticipantRole.Technician,
                        IsPrimary = true,
                        IsActive = true,
                        AssignedAt = now
                    });
                }
            }
        }

        private async Task SynchronizeNormalizedHistoricalRelationsAsync(CancellationToken cancellationToken)
        {
            var requestEntries = ChangeTracker.Entries<Request>()
                .Where(entry => entry.State == EntityState.Added
                    || (entry.State == EntityState.Modified
                        && entry.Property(request => request.EquipmentUnitId).IsModified))
                .ToList();

            foreach (var entry in requestEntries)
            {
                var request = entry.Entity;
                if (entry.State == EntityState.Added)
                {
                    if (request.EquipmentUnitId.HasValue
                        && !request.EquipmentUnitLinks.Any(link => link.EquipmentUnitId == request.EquipmentUnitId.Value && link.IsActive))
                    {
                        request.EquipmentUnitLinks.Add(new RequestEquipmentUnit
                        {
                            EquipmentUnitId = request.EquipmentUnitId.Value,
                            IsLegacyPrimary = true,
                            IsActive = true
                        });
                    }

                    continue;
                }

                var persistedLinks = await RequestEquipmentUnits
                    .IgnoreQueryFilters()
                    .AsTracking()
                    .Where(link => link.RequestId == request.Id)
                    .ToListAsync(cancellationToken);
                persistedLinks = persistedLinks
                    .Concat(ChangeTracker.Entries<RequestEquipmentUnit>()
                        .Where(linkEntry => linkEntry.State != EntityState.Deleted
                            && (linkEntry.Entity.RequestId == request.Id || linkEntry.Entity.Request == request))
                        .Select(linkEntry => linkEntry.Entity))
                    .Distinct()
                    .ToList();

                foreach (var legacyLink in persistedLinks.Where(link => link.IsLegacyPrimary))
                {
                    if (request.EquipmentUnitId.HasValue
                        && legacyLink.EquipmentUnitId == request.EquipmentUnitId.Value)
                    {
                        legacyLink.IsActive = true;
                        legacyLink.DeactivatedDate = null;
                        continue;
                    }

                    legacyLink.IsLegacyPrimary = false;
                    legacyLink.IsActive = false;
                    legacyLink.DeactivatedDate = DateTime.UtcNow;
                }

                if (request.EquipmentUnitId.HasValue)
                {
                    var currentLink = persistedLinks.FirstOrDefault(link => link.EquipmentUnitId == request.EquipmentUnitId.Value);
                    if (currentLink == null)
                    {
                        RequestEquipmentUnits.Add(new RequestEquipmentUnit
                        {
                            RequestId = request.Id,
                            EquipmentUnitId = request.EquipmentUnitId.Value,
                            IsLegacyPrimary = true,
                            IsActive = true
                        });
                    }
                    else
                    {
                        currentLink.IsLegacyPrimary = true;
                        currentLink.IsActive = true;
                        currentLink.DeactivatedDate = null;
                    }
                }
            }

            var maintenanceEntries = ChangeTracker.Entries<Maintenance>()
                .Where(entry => entry.State == EntityState.Added
                    || (entry.State == EntityState.Modified
                        && entry.Property(maintenance => maintenance.RequestId).IsModified))
                .ToList();

            foreach (var entry in maintenanceEntries)
            {
                var maintenance = entry.Entity;
                if (entry.State == EntityState.Added)
                {
                    if (maintenance.RequestId.HasValue
                        && !maintenance.RequestLinks.Any(link => link.RequestId == maintenance.RequestId.Value && link.IsActive))
                    {
                        maintenance.RequestLinks.Add(new MaintenanceRequest
                        {
                            RequestId = maintenance.RequestId.Value,
                            IsLegacyPrimary = true,
                            IsActive = true
                        });
                    }

                    continue;
                }

                var persistedLinks = await MaintenanceRequests
                    .IgnoreQueryFilters()
                    .AsTracking()
                    .Where(link => link.MaintenanceId == maintenance.Id)
                    .ToListAsync(cancellationToken);
                persistedLinks = persistedLinks
                    .Concat(ChangeTracker.Entries<MaintenanceRequest>()
                        .Where(linkEntry => linkEntry.State != EntityState.Deleted
                            && (linkEntry.Entity.MaintenanceId == maintenance.Id || linkEntry.Entity.Maintenance == maintenance))
                        .Select(linkEntry => linkEntry.Entity))
                    .Distinct()
                    .ToList();

                foreach (var legacyLink in persistedLinks.Where(link => link.IsLegacyPrimary))
                {
                    if (maintenance.RequestId.HasValue
                        && legacyLink.RequestId == maintenance.RequestId.Value)
                    {
                        legacyLink.IsActive = true;
                        legacyLink.DeactivatedDate = null;
                        continue;
                    }

                    legacyLink.IsLegacyPrimary = false;
                    legacyLink.IsActive = false;
                    legacyLink.DeactivatedDate = DateTime.UtcNow;
                }

                if (maintenance.RequestId.HasValue)
                {
                    var currentLink = persistedLinks.FirstOrDefault(link => link.RequestId == maintenance.RequestId.Value);
                    if (currentLink == null)
                    {
                        MaintenanceRequests.Add(new MaintenanceRequest
                        {
                            MaintenanceId = maintenance.Id,
                            RequestId = maintenance.RequestId.Value,
                            IsLegacyPrimary = true,
                            IsActive = true
                        });
                    }
                    else
                    {
                        currentLink.IsLegacyPrimary = true;
                        currentLink.IsActive = true;
                        currentLink.DeactivatedDate = null;
                    }
                }
            }
        }

        public new DbSet<User> Users { get; set; } = null!;
        public DbSet<VerificationFault> VerificationFaults { get; set; } = null!;
        public DbSet<Person> People { get; set; } = null!;
        public DbSet<Faculty> Faculties { get; set; } = null!;
        public DbSet<Laboratory> Laboratories { get; set; } = null!;
        public DbSet<Country> Countries { get; set; } = null!;
        public DbSet<City> Cities { get; set; } = null!;

        public DbSet<Equipment> Equipments { get; set; } = null!;
        public DbSet<EquipmentUnit> EquipmentUnits { get; set; } = null!;
        public DbSet<EquipmentStateHistory> EquipmentStateHistories { get; set; } = null!;
        public DbSet<EquipmentNote> EquipmentNotes { get; set; } = null!;
        public DbSet<Request> Requests { get; set; } = null!;
        public DbSet<Maintenance> Maintenances { get; set; } = null!;
        public DbSet<Notification> Notifications { get; set; }
        public DbSet<CostDetail> CostDetails { get; set; } = null!;
        public DbSet<MaintenancePlan> MaintenancePlans { get; set; } = null!;
        public DbSet<Verification> Verifications { get; set; } = null!;
        public DbSet<VerificationCheckItem> VerificationCheckItems { get; set; } = null!;
        public DbSet<VerificationCheckResult> VerificationCheckResults { get; set; } = null!;
        public DbSet<Departure> Departures { get; set; } = null!;
        public DbSet<DepartureItem> DepartureItems { get; set; } = null!;
        public DbSet<Intern> Interns { get; set; } = null!;
        public DbSet<Extern> Externs { get; set; } = null!;
        public DbSet<Career> Careers { get; set; } = null!;
        public DbSet<Management> Managements { get; set; } = null!;
        public DbSet<ManagementPlan> ManagementPlans { get; set; } = null!;
        public DbSet<MaintenanceTask> MaintenanceTasks { get; set; } = null!;
        public DbSet<HistoricalVerificationQuarantine> HistoricalVerificationQuarantines { get; set; } = null!;
        public DbSet<ImportBatch> ImportBatches { get; set; } = null!;
        public DbSet<DataQualityIssue> DataQualityIssues { get; set; } = null!;
        public DbSet<MaintenanceParticipant> MaintenanceParticipants { get; set; } = null!;
        public DbSet<PersonAlias> PersonAliases { get; set; } = null!;
        public DbSet<PersonRoleAssignment> PersonRoleAssignments { get; set; } = null!;
        public DbSet<Article> Articles { get; set; } = null!;
        public DbSet<RequestEquipmentUnit> RequestEquipmentUnits { get; set; } = null!;
        public DbSet<MaintenanceRequest> MaintenanceRequests { get; set; } = null!;
        public DbSet<ImportSourceRow> ImportSourceRows { get; set; } = null!;
        public DbSet<EquipmentClassificationDecision> EquipmentClassificationDecisions { get; set; } = null!;
        public DbSet<Subject> Subjects { get; set; } = null!;
        public DbSet<Group> Groups { get; set; } = null!;
        public DbSet<Planning> Plannings { get; set; } = null!;
        public DbSet<PlanningRequirement> PlanningRequirements { get; set; } = null!;
        public DbSet<UndatedL3Request> UndatedL3Requests { get; set; } = null!;
        public DbSet<UndatedL3RequestLine> UndatedL3RequestLines { get; set; } = null!;
        public DbSet<L5Incident> L5Incidents { get; set; } = null!;
        public DbSet<PlanningReview> PlanningReviews { get; set; } = null!;
        public DbSet<PlanningReviewLine> PlanningReviewLines { get; set; } = null!;
        public DbSet<PlanningAssignment> PlanningAssignments { get; set; } = null!;
        public DbSet<MaterialAllocation> MaterialAllocations { get; set; } = null!;
        public DbSet<AcademicWeek> AcademicWeeks { get; set; } = null!;
        public DbSet<AcademicDay> AcademicDays { get; set; } = null!;
        public DbSet<ClassPeriod> ClassPeriods { get; set; } = null!;
        public DbSet<Rescheduling> Reschedulings { get; set; } = null!;
        public DbSet<DayRecovery> DayRecoveries { get; set; } = null!;
        public DbSet<Campus> Campuses { get; set; } = null!;
        public DbSet<CourseGroup> CourseGroups { get; set; } = null!;
        public DbSet<StudentGroup> StudentGroups { get; set; } = null!;
        public DbSet<CourseGroupScheduleSlot> CourseGroupScheduleSlots { get; set; } = null!;
        public DbSet<Practice> Practices { get; set; } = null!;
        public DbSet<PracticeRequirement> PracticeRequirements { get; set; } = null!;
        public DbSet<SubjectKitItem> SubjectKitItems { get; set; } = null!;
        public DbSet<ArticleCategory> ArticleCategories { get; set; } = null!;
        public DbSet<MeasurementUnit> MeasurementUnits { get; set; } = null!;
        public DbSet<ArticleStock> ArticleStocks { get; set; } = null!;
        public DbSet<PracticeSchedule> PracticeSchedules { get; set; } = null!;
        public DbSet<DepartureReturn> DepartureReturns { get; set; } = null!;
        public DbSet<DepartureReturnItem> DepartureReturnItems { get; set; } = null!;

        // Práctica libre de estudiantes (2026-11-23)
        public DbSet<StudentProfile> StudentProfiles { get; set; } = null!;
        public DbSet<FreePracticeSlot> FreePracticeSlots { get; set; } = null!;
        public DbSet<SlotReservation> SlotReservations { get; set; } = null!;
        public DbSet<SlotReservationItem> SlotReservationItems { get; set; } = null!;
        public DbSet<StudentIncident> StudentIncidents { get; set; } = null!;


        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<User>().ToTable("Users");
            modelBuilder.Entity<IdentityRole<int>>().ToTable("Roles");
            modelBuilder.Entity<IdentityUserRole<int>>().ToTable("UserRoles");
            modelBuilder.Entity<IdentityUserClaim<int>>().ToTable("UserClaims");
            modelBuilder.Entity<IdentityUserLogin<int>>().ToTable("UserLogins");
            modelBuilder.Entity<IdentityRoleClaim<int>>().ToTable("RoleClaims");
            modelBuilder.Entity<IdentityUserToken<int>>().ToTable("UserTokens");

            modelBuilder.Entity<EquipmentUnit>().Property(e => e.AcquisitionValue).HasPrecision(18, 2);
            modelBuilder.Entity<Maintenance>().Property(m => m.EstimatedCost).HasPrecision(18, 2);
            modelBuilder.Entity<Maintenance>().Property(m => m.ActualCost).HasPrecision(18, 2);
            modelBuilder.Entity<CostDetail>().Property(d => d.UnitPrice).HasPrecision(18, 2);
            modelBuilder.Entity<CostDetail>().Property(d => d.Quantity).HasPrecision(10, 2);
            modelBuilder.Entity<MaintenancePlan>().Property(p => p.EstimatedTime).HasPrecision(10, 2);
            modelBuilder.Entity<MaintenancePlan>().Property(p => p.ActualTime).HasPrecision(10, 2);

            modelBuilder.Entity<User>().HasIndex(u => u.IdentityCard).IsUnique().HasFilter("[Status] <> 2");
            modelBuilder.Entity<EquipmentUnit>().HasIndex(e => e.InventoryNumber).IsUnique().HasFilter("[CurrentStatus] <> 99");
            modelBuilder.Entity<Laboratory>().HasIndex(l => l.Code).IsUnique().HasFilter("[Status] <> 2");
            // Sedes (campus) y códigos maestros únicos según la base estructural del cliente.
            modelBuilder.Entity<Campus>().HasIndex(c => c.Code).IsUnique();
            modelBuilder.Entity<Campus>().HasOne(c => c.City).WithMany().HasForeignKey(c => c.CityId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Campus>().ToTable(table => table.HasCheckConstraint("CK_Campuses_Status", "[Status] BETWEEN 0 AND 2"));
            modelBuilder.Entity<Laboratory>().HasOne(l => l.Campus).WithMany(c => c.Laboratories).HasForeignKey(l => l.CampusId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Faculty>().HasIndex(f => f.Code).IsUnique().HasFilter("[Code] IS NOT NULL AND [Code] <> ''");
            modelBuilder.Entity<Subject>().HasIndex(x => x.Code).IsUnique().HasFilter("[Code] <> ''");

            // Catálogo académico y de artículos (base estructural del cliente). Borrado lógico por Status; sin cascadas.
            modelBuilder.Entity<Subject>().HasIndex(x => new { x.CareerId, x.Name }).IsUnique().HasFilter("[CareerId] IS NOT NULL");
            modelBuilder.Entity<Subject>().HasOne(x => x.Career).WithMany().HasForeignKey(x => x.CareerId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Subject>().ToTable(t => t.HasCheckConstraint("CK_Subjects_Status", "[Status] BETWEEN 0 AND 2"));

            modelBuilder.Entity<CourseGroup>().HasIndex(g => g.Code).IsUnique();
            modelBuilder.Entity<CourseGroup>().HasIndex(g => new { g.ManagementId, g.SubjectId, g.Name }).IsUnique().HasFilter("[Status] <> 2");
            modelBuilder.Entity<CourseGroup>().HasQueryFilter(g => g.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<CourseGroup>().HasOne(g => g.Management).WithMany().HasForeignKey(g => g.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CourseGroup>().HasOne(g => g.Subject).WithMany().HasForeignKey(g => g.SubjectId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CourseGroup>().HasOne(g => g.TeacherPerson).WithMany().HasForeignKey(g => g.TeacherPersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CourseGroup>().HasOne(g => g.Laboratory).WithMany().HasForeignKey(g => g.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CourseGroup>().HasOne(g => g.StudentGroup).WithMany(s => s.Subjects)
                .HasForeignKey(g => g.StudentGroupId).OnDelete(DeleteBehavior.Restrict);

            // Grupo de estudiantes (carrera + semestre + letra): nombre único por gestión, carrera y semestre.
            modelBuilder.Entity<StudentGroup>().HasIndex(g => g.Code).IsUnique();
            modelBuilder.Entity<StudentGroup>().HasIndex(g => new { g.ManagementId, g.CareerId, g.Semester, g.Name }).IsUnique().HasFilter("[Status] <> 2");
            modelBuilder.Entity<StudentGroup>().HasOne(g => g.Management).WithMany().HasForeignKey(g => g.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<StudentGroup>().HasOne(g => g.Career).WithMany().HasForeignKey(g => g.CareerId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<StudentGroup>().HasOne(g => g.Laboratory).WithMany().HasForeignKey(g => g.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<StudentGroup>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_StudentGroups_Status", "[Status] BETWEEN 0 AND 2");
                t.HasCheckConstraint("CK_StudentGroups_Semester", "[Semester] BETWEEN 1 AND 12");
            });

            modelBuilder.Entity<CourseGroup>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_CourseGroups_Status", "[Status] BETWEEN 0 AND 2");
                t.HasCheckConstraint("CK_CourseGroups_Weekday", "[Weekday] IS NULL OR [Weekday] BETWEEN 1 AND 6");
                t.HasCheckConstraint("CK_CourseGroups_Times", "[StartTime] IS NULL OR [EndTime] IS NULL OR [EndTime] > [StartTime]");
            });

            // Horario semanal del grupo: un registro por (grupo, día, periodo).
            modelBuilder.Entity<CourseGroupScheduleSlot>().HasIndex(s => new { s.CourseGroupId, s.Weekday, s.ClassPeriodId }).IsUnique();

            // Práctica libre de estudiantes: todo con Restrict (sin cascadas múltiples) y sin borrados físicos desde la app.
            modelBuilder.Entity<StudentProfile>().HasIndex(p => p.UserId).IsUnique();
            modelBuilder.Entity<StudentProfile>().HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<FreePracticeSlot>().HasIndex(s => s.Code).IsUnique();
            modelBuilder.Entity<FreePracticeSlot>().HasIndex(s => new { s.Date, s.LaboratoryId });
            modelBuilder.Entity<FreePracticeSlot>().HasOne(s => s.Laboratory).WithMany().HasForeignKey(s => s.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<FreePracticeSlot>().HasOne(s => s.StartPeriod).WithMany().HasForeignKey(s => s.StartPeriodId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<SlotReservation>().HasOne(r => r.Slot).WithMany(s => s.Reservations).HasForeignKey(r => r.FreePracticeSlotId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<SlotReservation>().HasOne(r => r.Student).WithMany(p => p.Reservations).HasForeignKey(r => r.StudentProfileId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<SlotReservation>().HasIndex(r => new { r.StudentProfileId, r.Status });
            modelBuilder.Entity<SlotReservationItem>().HasOne(i => i.Reservation).WithMany(r => r.Items).HasForeignKey(i => i.SlotReservationId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<SlotReservationItem>().HasOne(i => i.Article).WithMany().HasForeignKey(i => i.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<StudentIncident>().HasOne(i => i.Student).WithMany(p => p.Incidents).HasForeignKey(i => i.StudentProfileId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<StudentIncident>().HasOne(i => i.Reservation).WithMany().HasForeignKey(i => i.SlotReservationId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CourseGroupScheduleSlot>().HasOne(s => s.CourseGroup).WithMany(g => g.ScheduleSlots)
                .HasForeignKey(s => s.CourseGroupId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<CourseGroupScheduleSlot>().HasOne(s => s.ClassPeriod).WithMany()
                .HasForeignKey(s => s.ClassPeriodId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CourseGroupScheduleSlot>().HasQueryFilter(s => s.CourseGroup!.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<CourseGroupScheduleSlot>().ToTable(t =>
                t.HasCheckConstraint("CK_CourseGroupScheduleSlots_Weekday", "[Weekday] BETWEEN 1 AND 6"));

            modelBuilder.Entity<Practice>().HasIndex(x => x.Code).IsUnique();
            modelBuilder.Entity<Practice>().HasQueryFilter(x => x.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<Practice>().HasOne(x => x.Subject).WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Practice>().ToTable(t => t.HasCheckConstraint("CK_Practices_Status", "[Status] BETWEEN 0 AND 2"));

            modelBuilder.Entity<PracticeRequirement>().HasIndex(r => new { r.PracticeId, r.ArticleId }).IsUnique().HasFilter("[IsRemoved] = 0");
            modelBuilder.Entity<PracticeRequirement>().HasIndex(r => r.Code).IsUnique().HasFilter("[Code] IS NOT NULL");
            modelBuilder.Entity<PracticeRequirement>().HasQueryFilter(r => !r.IsRemoved);
            modelBuilder.Entity<PracticeRequirement>().Property(r => r.Quantity).HasPrecision(12, 2);
            modelBuilder.Entity<PracticeRequirement>().HasOne(r => r.Practice).WithMany(p => p.Requirements).HasForeignKey(r => r.PracticeId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeRequirement>().HasOne(r => r.Article).WithMany().HasForeignKey(r => r.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeRequirement>().ToTable(t => t.HasCheckConstraint("CK_PracticeRequirements_Quantity", "[Quantity] IS NULL OR [Quantity] > 0"));
            modelBuilder.Entity<SubjectKitItem>().HasIndex(k => new { k.SubjectId, k.ArticleId }).IsUnique().HasFilter("[IsRemoved] = 0");
            modelBuilder.Entity<SubjectKitItem>().HasQueryFilter(k => !k.IsRemoved);
            modelBuilder.Entity<SubjectKitItem>().Property(k => k.Quantity).HasPrecision(12, 2);
            modelBuilder.Entity<SubjectKitItem>().HasOne(k => k.Subject).WithMany().HasForeignKey(k => k.SubjectId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<SubjectKitItem>().HasOne(k => k.Article).WithMany().HasForeignKey(k => k.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<SubjectKitItem>().ToTable(t => t.HasCheckConstraint("CK_SubjectKitItems_Quantity", "[Quantity] > 0"));

            modelBuilder.Entity<ArticleCategory>().HasIndex(c => c.Code).IsUnique();
            modelBuilder.Entity<ArticleCategory>().HasIndex(c => c.Name).IsUnique();
            modelBuilder.Entity<ArticleCategory>().ToTable(t => t.HasCheckConstraint("CK_ArticleCategories_Status", "[Status] BETWEEN 0 AND 2"));
            modelBuilder.Entity<MeasurementUnit>().HasIndex(u => u.Code).IsUnique();
            modelBuilder.Entity<MeasurementUnit>().HasIndex(u => u.Name).IsUnique();
            modelBuilder.Entity<MeasurementUnit>().ToTable(t => t.HasCheckConstraint("CK_MeasurementUnits_Status", "[Status] BETWEEN 0 AND 2"));

            modelBuilder.Entity<Article>().HasIndex(a => a.Name).IsUnique().HasFilter("[Status] <> 2").HasDatabaseName("UX_Articles_Name_Active");
            modelBuilder.Entity<Article>().HasIndex(a => a.ReviewStatus);
            modelBuilder.Entity<Article>().HasOne(a => a.ArticleCategory).WithMany().HasForeignKey(a => a.ArticleCategoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Article>().HasOne(a => a.MeasurementUnit).WithMany().HasForeignKey(a => a.MeasurementUnitId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Article>().HasOne(a => a.Equipment).WithMany().HasForeignKey(a => a.EquipmentId).OnDelete(DeleteBehavior.Restrict);


            // Programación de prácticas (V4 ProgramacionPracticas) y anulación lógica de costos.
            modelBuilder.Entity<PracticeSchedule>().HasQueryFilter(x => !x.IsDeleted);
            modelBuilder.Entity<PracticeSchedule>().HasIndex(x => x.Code).IsUnique();
            modelBuilder.Entity<PracticeSchedule>().HasIndex(x => new { x.ManagementId, x.PracticeId, x.GroupName }).IsUnique().HasFilter("[IsDeleted] = 0");
            modelBuilder.Entity<PracticeSchedule>().HasOne(x => x.Management).WithMany().HasForeignKey(x => x.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeSchedule>().HasOne(x => x.Subject).WithMany().HasForeignKey(x => x.SubjectId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeSchedule>().HasOne(x => x.Practice).WithMany().HasForeignKey(x => x.PracticeId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeSchedule>().HasOne(x => x.CourseGroup).WithMany().HasForeignKey(x => x.CourseGroupId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeSchedule>().HasOne(x => x.TeacherPerson).WithMany().HasForeignKey(x => x.TeacherPersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeSchedule>().HasOne(x => x.Laboratory).WithMany().HasForeignKey(x => x.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeSchedule>().HasOne(x => x.AcademicWeek).WithMany().HasForeignKey(x => x.AcademicWeekId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PracticeSchedule>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_PracticeSchedules_Status", "[Status] IN (0, 1, 2, 3, 9)");
                t.HasCheckConstraint("CK_PracticeSchedules_Week", "[WeekNumber] IS NULL OR [WeekNumber] BETWEEN 1 AND 30");
                t.HasCheckConstraint("CK_PracticeSchedules_Times", "[StartTime] IS NULL OR [EndTime] IS NULL OR [EndTime] > [StartTime]");
                t.HasCheckConstraint("CK_PracticeSchedules_Counts", "([StudentCount] IS NULL OR [StudentCount] >= 0) AND ([ScalingFactor] IS NULL OR [ScalingFactor] >= 0)");
            });
            modelBuilder.Entity<CostDetail>().HasQueryFilter(c => !c.IsVoided);
            modelBuilder.Entity<CostDetail>().ToTable(t => t.HasCheckConstraint("CK_CostDetails_Voided", "[IsVoided] = 0 OR [VoidedDate] IS NOT NULL"));

            modelBuilder.Entity<ArticleStock>().HasIndex(x => new { x.LaboratoryId, x.ArticleId }).IsUnique();
            modelBuilder.Entity<ArticleStock>().Property(x => x.AvailableQuantity).HasPrecision(12, 2);
            modelBuilder.Entity<ArticleStock>().HasOne(x => x.Laboratory).WithMany().HasForeignKey(x => x.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ArticleStock>().HasOne(x => x.Article).WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ArticleStock>().ToTable(t => t.HasCheckConstraint("CK_ArticleStocks_Quantity", "[AvailableQuantity] >= 0"));
            modelBuilder.Entity<ImportBatch>().HasIndex(batch => batch.Code).IsUnique();
            modelBuilder.Entity<Management>().HasIndex(m => m.Code).IsUnique().HasFilter("[Status] <> 99");
            // Una gestión Activa por tipo: la preventiva del semestre convive con la correctiva del mismo semestre.
            modelBuilder.Entity<Management>().HasIndex(m => new { m.Type, m.Status }).IsUnique().HasFilter("[Status] = 0");
            // Un plan ABIERTO por unidad y gestión: en el correctivo, cerrado un proceso, la unidad puede abrir otro.
            // En el preventivo la unicidad completa la garantizan PlanAssets, la sincronización y Details (miran planes en cualquier estado).
            modelBuilder.Entity<ManagementPlan>().HasIndex(p => new { p.ManagementId, p.EquipmentUnitId }).IsUnique().HasFilter("[EquipmentUnitId] IS NOT NULL AND [PlanStatus] <> 2");
            modelBuilder.Entity<VerificationCheckResult>().HasIndex(r => new { r.VerificationId, r.CheckItemId }).IsUnique();
            modelBuilder.Entity<MaintenanceParticipant>().HasIndex(p => new { p.MaintenanceId, p.PersonId, p.Role }).IsUnique().HasFilter("[IsActive] = 1");
            modelBuilder.Entity<MaintenanceParticipant>().HasIndex(p => p.MaintenanceId).IsUnique().HasFilter("[IsPrimary] = 1 AND [IsActive] = 1");
            modelBuilder.Entity<PersonAlias>().HasIndex(a => new { a.PersonId, a.NormalizedAlias }).IsUnique();
            modelBuilder.Entity<PersonAlias>().HasIndex(a => a.PersonId).IsUnique().HasFilter("[IsPreferred] = 1");
            modelBuilder.Entity<PersonRoleAssignment>().HasIndex(r => new { r.PersonId, r.Role }).IsUnique().HasFilter("[IsActive] = 1");
            modelBuilder.Entity<DataQualityIssue>().HasIndex(issue => new { issue.ImportBatchId, issue.IssueCode, issue.EntityName });
            modelBuilder.Entity<Equipment>().HasIndex(e => e.CatalogCode).IsUnique().HasFilter("[CatalogCode] IS NOT NULL");
            modelBuilder.Entity<Equipment>().HasIndex(e => new { e.ClassificationReviewStatus, e.Category });
            modelBuilder.Entity<EquipmentClassificationDecision>().HasIndex(d => d.DecisionKey).IsUnique();
            modelBuilder.Entity<EquipmentClassificationDecision>().HasIndex(d => d.EquipmentId).IsUnique().HasFilter("[EffectiveTo] IS NULL");
            modelBuilder.Entity<EquipmentClassificationDecision>().HasIndex(d => d.ImportBatchId);
            modelBuilder.Entity<EquipmentClassificationDecision>().HasIndex(d => d.ImportSourceRowId);
            modelBuilder.Entity<Career>().HasIndex(c => c.Code).IsUnique().HasFilter("[Code] IS NOT NULL");
            modelBuilder.Entity<Person>().HasIndex(p => p.ActorCode).IsUnique().HasFilter("[ActorCode] IS NOT NULL");
            modelBuilder.Entity<Article>().HasIndex(a => a.Code).IsUnique();
            modelBuilder.Entity<RequestEquipmentUnit>().HasIndex(link => new { link.RequestId, link.EquipmentUnitId }).IsUnique();
            modelBuilder.Entity<MaintenanceRequest>().HasIndex(link => new { link.MaintenanceId, link.RequestId }).IsUnique();
            modelBuilder.Entity<ImportSourceRow>().HasIndex(row => new { row.ImportBatchId, row.SourceRowKey, row.TargetEntityName }).IsUnique();
            modelBuilder.Entity<DataQualityIssue>().HasIndex(issue => new { issue.ImportBatchId, issue.SourceSheet, issue.SourceRowNumber });
            modelBuilder.Entity<MaintenancePlan>().HasIndex(plan => plan.PlanCode).IsUnique().HasFilter("[PlanCode] IS NOT NULL");
            modelBuilder.Entity<MaintenancePlan>().HasIndex(plan => plan.HistoricalSourceKey).IsUnique().HasFilter("[HistoricalSourceKey] IS NOT NULL");

            // Bloque 5A: Índices de Performance
            modelBuilder.Entity<EquipmentUnit>().HasIndex(e => e.CurrentStatus);
            modelBuilder.Entity<Maintenance>().HasIndex(m => m.Status);
            modelBuilder.Entity<ManagementPlan>().HasIndex(p => new { p.PlanStatus, p.ManagementId });
            modelBuilder.Entity<ManagementPlan>().HasIndex(p => new { p.CurrentPhase, p.ManagementId });
            modelBuilder.Entity<Management>().HasIndex(m => new { m.Type, m.Status, m.Year, m.Semester });
            modelBuilder.Entity<Notification>().HasIndex(n => new { n.ManagementId, n.ManagementType, n.Scope, n.IsRead });

            modelBuilder.Entity<User>().Property(u => u.Status).HasDefaultValue(GeneralStatus.Activo);
            modelBuilder.Entity<Faculty>().Property(f => f.Status).HasDefaultValue(GeneralStatus.Activo);
            modelBuilder.Entity<Laboratory>().Property(l => l.Status).HasDefaultValue(GeneralStatus.Activo);
            modelBuilder.Entity<Country>().Property(c => c.Status).HasDefaultValue(GeneralStatus.Activo);
            modelBuilder.Entity<City>().Property(c => c.Status).HasDefaultValue(GeneralStatus.Activo);
            modelBuilder.Entity<EquipmentUnit>().Property(e => e.CurrentStatus).HasDefaultValue(EquipmentStatus.Operational);
            modelBuilder.Entity<Maintenance>().Property(m => m.Status).HasDefaultValue(MaintenanceStatus.Pending);
            modelBuilder.Entity<Request>().Property(s => s.Status).HasDefaultValue(RequestStatus.Pending);
            modelBuilder.Entity<Verification>().Property(v => v.Status).HasDefaultValue(VerificationStatus.Draft);
            modelBuilder.Entity<Career>().Property(c => c.Status).HasDefaultValue(GeneralStatus.Activo);
            modelBuilder.Entity<Equipment>().Property(e => e.Status).HasDefaultValue(GeneralStatus.Activo);
            modelBuilder.Entity<Equipment>().Property(e => e.ClassificationReviewStatus)
                .HasDefaultValue(EquipmentClassificationReviewStatus.LegacyInferred);
            modelBuilder.Entity<Article>().Property(a => a.Status).HasDefaultValue(GeneralStatus.Activo);
            modelBuilder.Entity<ImportBatch>().Property(batch => batch.ContractVersion).HasDefaultValue("legacy-v1");
            modelBuilder.Entity<RequestEquipmentUnit>().Property(link => link.IsActive).HasDefaultValue(true);
            modelBuilder.Entity<MaintenanceRequest>().Property(link => link.IsActive).HasDefaultValue(true);

            modelBuilder.Entity<User>().HasQueryFilter(u => u.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<Faculty>().HasQueryFilter(f => f.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<Laboratory>().HasQueryFilter(l => l.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<Country>().HasQueryFilter(p => p.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<City>().HasQueryFilter(c => c.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<Equipment>().HasQueryFilter(e => e.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<Article>().HasQueryFilter(a => a.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<RequestEquipmentUnit>().HasQueryFilter(link => link.IsActive
                && link.Request!.Status != RequestStatus.Cancelled
                && link.EquipmentUnit!.CurrentStatus != EquipmentStatus.Deleted);
            modelBuilder.Entity<MaintenanceRequest>().HasQueryFilter(link => link.IsActive
                && link.Maintenance!.Status != MaintenanceStatus.Cancelled
                && link.Request!.Status != RequestStatus.Cancelled);
            modelBuilder.Entity<Person>().HasQueryFilter(p => p.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<EquipmentUnit>().HasQueryFilter(e => e.CurrentStatus != EquipmentStatus.Deleted);
            modelBuilder.Entity<Maintenance>().HasQueryFilter(m => m.Status != MaintenanceStatus.Cancelled);
            modelBuilder.Entity<Request>().HasQueryFilter(s => s.Status != RequestStatus.Cancelled);
            modelBuilder.Entity<Verification>().HasQueryFilter(v => v.Status != VerificationStatus.Annulled);
            modelBuilder.Entity<VerificationCheckResult>().HasQueryFilter(r => r.Verification!.Status != VerificationStatus.Annulled);
            modelBuilder.Entity<Management>().HasQueryFilter(m => m.Status != ManagementStatus.Deleted);
            modelBuilder.Entity<ManagementPlan>().HasQueryFilter(p => p.Management!.Status != ManagementStatus.Deleted);

            modelBuilder.Entity<Departure>().HasQueryFilter(l => l.Status != LoanStatus.Cancelled);
            modelBuilder.Entity<DepartureItem>().HasQueryFilter(i => !i.IsRemoved);
            modelBuilder.Entity<Career>().HasQueryFilter(c => c.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<MaintenanceTask>().HasQueryFilter(t => !t.IsDeleted && t.Maintenance!.Status != MaintenanceStatus.Cancelled);
            modelBuilder.Entity<EquipmentNote>().HasQueryFilter(n => n.Equipment!.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<MaintenanceParticipant>().HasQueryFilter(p => p.IsActive
                && p.Maintenance!.Status != MaintenanceStatus.Cancelled
                && p.Person!.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<PersonAlias>().HasQueryFilter(a => a.Person!.Status != GeneralStatus.Eliminado);
            modelBuilder.Entity<PersonRoleAssignment>().HasQueryFilter(r => r.IsActive && r.Person!.Status != GeneralStatus.Eliminado);

            // Management Relationships
            modelBuilder.Entity<Management>().HasOne(m => m.Faculty).WithMany().HasForeignKey(m => m.FacultyId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Verification>().HasOne(v => v.Management).WithMany().HasForeignKey(v => v.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Request>().HasOne(r => r.Management).WithMany().HasForeignKey(r => r.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Maintenance>().HasOne(m => m.Management).WithMany().HasForeignKey(m => m.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<EquipmentUnit>().HasOne(e => e.Management).WithMany().HasForeignKey(e => e.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Departure>().HasOne(d => d.Management).WithMany().HasForeignKey(d => d.ManagementId).OnDelete(DeleteBehavior.Restrict);

            // Cascade fixes
            modelBuilder.Entity<ManagementPlan>().HasOne(p => p.Management).WithMany(m => m.ManagementPlans).HasForeignKey(p => p.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Notification>().HasOne(n => n.Management).WithMany().HasForeignKey(n => n.ManagementId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Request>().HasOne(r => r.Laboratory).WithMany().HasForeignKey(r => r.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Laboratory>().HasOne(l => l.City).WithMany().HasForeignKey(l => l.CityId).OnDelete(DeleteBehavior.SetNull);

            // Relationships
            modelBuilder.Entity<City>().HasOne(c => c.Country).WithMany(p => p.Cities).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Laboratory>().HasOne(l => l.Faculty).WithMany(f => f.Laboratories).OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Equipment>().HasOne(e => e.Country).WithMany(c => c.Equipments).HasForeignKey(e => e.CountryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Equipment>().HasOne(e => e.City).WithMany(c => c.Equipments).HasForeignKey(e => e.CityId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<EquipmentClassificationDecision>()
                .HasOne(d => d.Equipment)
                .WithMany(e => e.ClassificationDecisions)
                .HasForeignKey(d => d.EquipmentId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<EquipmentClassificationDecision>()
                .HasOne(d => d.ResponsiblePerson)
                .WithMany()
                .HasForeignKey(d => d.ResponsiblePersonId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<EquipmentClassificationDecision>()
                .HasOne(d => d.ImportBatch)
                .WithMany(batch => batch.EquipmentClassificationDecisions)
                .HasForeignKey(d => d.ImportBatchId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<EquipmentClassificationDecision>()
                .HasOne(d => d.ImportSourceRow)
                .WithMany(row => row.EquipmentClassificationDecisions)
                .HasForeignKey(d => d.ImportSourceRowId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<EquipmentClassificationDecision>()
                .HasOne(d => d.RecordedByUser)
                .WithMany()
                .HasForeignKey(d => d.RecordedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<EquipmentUnit>().HasOne(u => u.Laboratory).WithMany(l => l.EquipmentUnits).HasForeignKey(u => u.LaboratoryId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<EquipmentStateHistory>().HasOne(ee => ee.EquipmentUnit).WithMany(e => e.StateHistory).HasForeignKey(ee => ee.EquipmentUnitId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Maintenance>().HasOne(m => m.EquipmentUnit).WithMany(e => e.Maintenances).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Maintenance>().HasOne(m => m.Request).WithOne(s => s.Maintenance).HasForeignKey<Maintenance>(m => m.RequestId).OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CostDetail>().HasOne(d => d.Maintenance).WithMany(m => m.CostDetails).HasForeignKey(d => d.MaintenanceId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<CostDetail>().HasOne(d => d.Request).WithMany(r => r.CostDetails).HasForeignKey(d => d.RequestId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<Request>().HasOne(s => s.Equipment).WithMany().OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Verification>().HasOne(v => v.EquipmentUnit).WithMany(e => e.Verifications).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaintenancePlan>().HasOne(p => p.EquipmentUnit).WithMany(e => e.MaintenancePlans).HasForeignKey(p => p.EquipmentUnitId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<MaintenancePlan>().HasOne(p => p.Laboratory).WithMany(l => l.MaintenancePlans).HasForeignKey(p => p.LaboratoryId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<MaintenancePlan>().HasOne(p => p.Management).WithMany(m => m.HistoricalMaintenancePlans).HasForeignKey(p => p.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaintenancePlan>().HasOne(p => p.ResponsiblePerson).WithMany(person => person.ResponsibleMaintenancePlans).HasForeignKey(p => p.ResponsiblePersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaintenancePlan>().HasOne(p => p.ImportBatch).WithMany(batch => batch.MaintenancePlans).HasForeignKey(p => p.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaintenanceTask>().HasOne(t => t.Maintenance).WithMany(m => m.Tasks).HasForeignKey(t => t.MaintenanceId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<MaintenanceParticipant>().HasOne(p => p.Maintenance).WithMany(m => m.Participants).HasForeignKey(p => p.MaintenanceId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<MaintenanceParticipant>().HasOne(p => p.Person).WithMany(p => p.MaintenanceParticipations).HasForeignKey(p => p.PersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PersonAlias>().HasOne(a => a.Person).WithMany(p => p.Aliases).HasForeignKey(a => a.PersonId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PersonRoleAssignment>().HasOne(r => r.Person).WithMany(p => p.RoleAssignments).HasForeignKey(r => r.PersonId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<DataQualityIssue>().HasOne(i => i.ImportBatch).WithMany(b => b.DataQualityIssues).HasForeignKey(i => i.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DataQualityIssue>().HasOne(i => i.ResolvedByUser).WithMany().HasForeignKey(i => i.ResolvedByUserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Article>().HasOne(a => a.ImportBatch).WithMany().HasForeignKey(a => a.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<RequestEquipmentUnit>().HasOne(link => link.Request).WithMany(r => r.EquipmentUnitLinks).HasForeignKey(link => link.RequestId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<RequestEquipmentUnit>().HasOne(link => link.EquipmentUnit).WithMany(u => u.RequestLinks).HasForeignKey(link => link.EquipmentUnitId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaintenanceRequest>().HasOne(link => link.Maintenance).WithMany(m => m.RequestLinks).HasForeignKey(link => link.MaintenanceId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaintenanceRequest>().HasOne(link => link.Request).WithMany(r => r.MaintenanceLinks).HasForeignKey(link => link.RequestId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Request>().HasOne(r => r.RequestedByPerson).WithMany(p => p.RequestedRequests).HasForeignKey(r => r.RequestedByPersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Verification>().HasOne(v => v.ResponsiblePerson).WithMany(p => p.ResponsibleVerifications).HasForeignKey(v => v.ResponsiblePersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CostDetail>().HasOne(c => c.ProviderPerson).WithMany(p => p.ProvidedCostDetails).HasForeignKey(c => c.ProviderPersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ManagementPlan>().HasOne(p => p.ResponsiblePerson).WithMany(person => person.ResponsibleManagementPlans).HasForeignKey(p => p.ResponsiblePersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ImportSourceRow>().HasOne(row => row.ImportBatch).WithMany(batch => batch.SourceRows).HasForeignKey(row => row.ImportBatchId).OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Verification>()
                .HasIndex(v => v.HistoricalSourceKey)
                .IsUnique()
                .HasFilter("[HistoricalSourceKey] IS NOT NULL");
            modelBuilder.Entity<Request>()
                .HasIndex(r => r.HistoricalSourceKey)
                .IsUnique()
                .HasFilter("[HistoricalSourceKey] IS NOT NULL");
            modelBuilder.Entity<Maintenance>()
                .HasIndex(m => m.HistoricalSourceKey)
                .IsUnique()
                .HasFilter("[HistoricalSourceKey] IS NOT NULL");
            modelBuilder.Entity<CostDetail>()
                .HasIndex(c => c.HistoricalSourceKey)
                .IsUnique()
                .HasFilter("[HistoricalSourceKey] IS NOT NULL");
            modelBuilder.Entity<Departure>()
                .HasIndex(d => d.HistoricalSourceKey)
                .IsUnique()
                .HasFilter("[HistoricalSourceKey] IS NOT NULL");
            modelBuilder.Entity<HistoricalVerificationQuarantine>()
                .HasIndex(row => row.SourceKey)
                .IsUnique();

            modelBuilder.Entity<Departure>().HasOne(l => l.EquipmentUnit).WithMany(u => u.Departures).HasForeignKey(l => l.EquipmentUnitId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Departure>().HasOne(l => l.Borrower).WithMany(p => p.Departures).HasForeignKey(l => l.BorrowerId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Departure>().HasOne(d => d.OriginLaboratory).WithMany().HasForeignKey(d => d.OriginLaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Departure>().HasOne(d => d.ImportBatch).WithMany().HasForeignKey(d => d.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DepartureItem>().HasOne(item => item.Article).WithMany(article => article.DepartureItems).HasForeignKey(item => item.ArticleId).OnDelete(DeleteBehavior.Restrict);

            // Sprint 3B: Soft Delete para fallas
            modelBuilder.Entity<VerificationFault>().HasQueryFilter(e => !e.IsDeleted && e.Verification!.Status != VerificationStatus.Annulled);

            // ManagementPlan KardexHistory relationship
            modelBuilder.Entity<ManagementPlan>()
                .HasOne(p => p.KardexHistory)
                .WithMany()
                .HasForeignKey(p => p.KardexHistoryId)
                .OnDelete(DeleteBehavior.SetNull);

            // Departure Items relationship
            modelBuilder.Entity<Departure>()
                .HasMany(d => d.Items)
                .WithOne(i => i.Departure)
                .HasForeignKey(i => i.DepartureId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Laboratory>().HasOne(l => l.CreatedBy).WithMany().HasForeignKey(l => l.CreatedById).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Equipment>().HasOne(e => e.CreatedBy).WithMany().HasForeignKey(e => e.CreatedById).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Equipment>().HasMany(e => e.Notes).WithOne(n => n.Equipment).HasForeignKey(n => n.EquipmentId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<EquipmentUnit>().HasOne(u => u.CreatedBy).WithMany().HasForeignKey(u => u.CreatedById).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<EquipmentUnit>().HasOne(u => u.Equipment).WithMany(e => e.Units).HasForeignKey(u => u.EquipmentId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<EquipmentUnit>().HasOne(u => u.Career).WithMany(c => c.EquipmentUnits).HasForeignKey(u => u.CareerId).OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Career>().HasOne(c => c.Facultad).WithMany().HasForeignKey(c => c.FacultadId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Career>().HasOne(c => c.CreatedBy).WithMany().HasForeignKey(c => c.CreatedById).OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Person>().ToTable("People");
            modelBuilder.Entity<Intern>().ToTable("Interns");
            modelBuilder.Entity<Extern>().ToTable("Externs");

            modelBuilder.Entity<EquipmentUnit>().ToTable(table => table.HasCheckConstraint(
                "CK_EquipmentUnits_LocationResolution",
                "([LaboratoryId] IS NULL AND [LocationResolutionStatus] = 0) OR ([LaboratoryId] IS NOT NULL AND [LocationResolutionStatus] = 1)"));
            modelBuilder.Entity<EquipmentUnit>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_EquipmentUnits_CurrentStatus", "[CurrentStatus] IN (0, 1, 2, 3, 4, 5, 6, 10, 98, 99)");
                table.HasCheckConstraint("CK_EquipmentUnits_PhysicalCondition", "[PhysicalCondition] IS NULL OR [PhysicalCondition] BETWEEN 1 AND 5 OR [PhysicalCondition] = 9");
                table.HasCheckConstraint("CK_EquipmentUnits_AcquisitionValue", "[AcquisitionValue] IS NULL OR [AcquisitionValue] >= 0");
            });
            modelBuilder.Entity<Request>().ToTable(table => table.HasCheckConstraint(
                "CK_Requests_LocationResolution",
                "([LaboratoryId] IS NULL AND [LocationResolutionStatus] = 0) OR ([LaboratoryId] IS NOT NULL AND [LocationResolutionStatus] = 1)"));
            modelBuilder.Entity<Request>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_Requests_Priority", "[Priority] BETWEEN 0 AND 3 OR [Priority] = 9");
                table.HasCheckConstraint("CK_Requests_Status", "[Status] IN (0, 1, 2, 3, 4, 5, 98, 99)");
                table.HasCheckConstraint("CK_Requests_Type", "[Type] IN (1, 2, 3)");
            });
            modelBuilder.Entity<CostDetail>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_CostDetails_ExactlyOneParent", "CASE WHEN [RequestId] IS NULL THEN 0 ELSE 1 END + CASE WHEN [MaintenanceId] IS NULL THEN 0 ELSE 1 END = 1");
                table.HasCheckConstraint("CK_CostDetails_PositiveValues", "[Quantity] > 0 AND [UnitPrice] >= 0");
                table.HasCheckConstraint("CK_CostDetails_Category", "[Category] IN (0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 99)");
            });
            modelBuilder.Entity<Maintenance>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_Maintenances_CompletionPercentage", "[CompletionPercentage] BETWEEN 0 AND 100");
                table.HasCheckConstraint("CK_Maintenances_NonNegativeCosts", "([EstimatedCost] IS NULL OR [EstimatedCost] >= 0) AND ([ActualCost] IS NULL OR [ActualCost] >= 0)");
                table.HasCheckConstraint("CK_Maintenances_ExecutionDates", "[StartDate] IS NULL OR [EndDate] IS NULL OR [EndDate] >= [StartDate]");
                table.HasCheckConstraint("CK_Maintenances_Type", "[MaintenanceType] IN (1, 2, 3, 4, 5, 9, 99)");
                table.HasCheckConstraint("CK_Maintenances_ServiceType", "[ServiceType] IN (0, 1, 9)");
                table.HasCheckConstraint("CK_Maintenances_Status", "[Status] IN (0, 1, 2, 3, 99)");
                table.HasCheckConstraint("CK_Maintenances_Satisfaction", "[SatisfactionLevel] IS NULL OR [SatisfactionLevel] BETWEEN 1 AND 5");
            });
            modelBuilder.Entity<Management>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_Managements_Year", "[Year] BETWEEN 1900 AND 2100");
                table.HasCheckConstraint("CK_Managements_Semester", "[Semester] IN (0, 1, 2)");
                table.HasCheckConstraint("CK_Managements_Status", "[Status] IN (0, 1, 2, 99)");
                table.HasCheckConstraint("CK_Managements_Type", "[Type] IN (0, 1, 9)");
                table.HasCheckConstraint("CK_Managements_ClassDates", "[ClassesStartDate] IS NULL OR [ClassesEndDate] IS NULL OR [ClassesEndDate] >= [ClassesStartDate]");
            });
            modelBuilder.Entity<ManagementPlan>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_ManagementPlans_Weeks", "([PlannedWeek] IS NULL OR [PlannedWeek] BETWEEN 1 AND 8) AND ([ExecutedWeek] IS NULL OR [ExecutedWeek] BETWEEN 1 AND 8)");
                table.HasCheckConstraint("CK_ManagementPlans_Phase", "[CurrentPhase] BETWEEN 1 AND 6");
                table.HasCheckConstraint("CK_ManagementPlans_State", "[CurrentState] BETWEEN 1 AND 9");
                table.HasCheckConstraint("CK_ManagementPlans_Status", "[PlanStatus] BETWEEN 0 AND 3");
            });
            modelBuilder.Entity<VerificationCheckResult>().ToTable(table => table.HasCheckConstraint(
                "CK_VerificationCheckResults_Result", "[Result] IN (0, 1)"));
            modelBuilder.Entity<Verification>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_Verifications_PhysicalCondition", "[PhysicalCondition] BETWEEN 1 AND 5 OR [PhysicalCondition] = 9");
                table.HasCheckConstraint("CK_Verifications_Status", "[Status] IN (0, 1, 2, 3, 99)");
                table.HasCheckConstraint("CK_Verifications_ObservedEquipmentStatus", "[ObservedEquipmentStatus] IS NULL OR [ObservedEquipmentStatus] IN (0, 1, 2, 3, 4, 5, 6, 10, 98, 99)");
            });
            modelBuilder.Entity<Equipment>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_Equipments_Category", "[Category] BETWEEN 0 AND 2");
                table.HasCheckConstraint("CK_Equipments_UtensilType", "[UtensilType] IS NULL OR [UtensilType] BETWEEN 0 AND 11");
                table.HasCheckConstraint("CK_Equipments_TypeClassification", "[TypeClassification] IS NULL OR [TypeClassification] BETWEEN 0 AND 15");
                table.HasCheckConstraint("CK_Equipments_ClassificationReviewStatus", "[ClassificationReviewStatus] IN (0, 1, 2)");
                table.HasCheckConstraint(
                    "CK_Equipments_ConfirmedClassificationHierarchy",
                    "[ClassificationReviewStatus] <> 2 OR " +
                    "(([Category] = 0 AND [TypeClassification] IS NOT NULL AND [UtensilType] IS NULL " +
                    "AND ([TypeClassification] <> 7 OR LEN(LTRIM(RTRIM(COALESCE([OtherClassificationDetail], '')))) > 0)) " +
                    "OR ([Category] = 1 AND [TypeClassification] IS NULL AND [UtensilType] BETWEEN 1 AND 11 " +
                    "AND ([UtensilType] <> 11 OR LEN(LTRIM(RTRIM(COALESCE([OtherClassificationDetail], '')))) > 0)) " +
                    "OR ([Category] = 2 AND [TypeClassification] IS NULL AND [UtensilType] IS NULL " +
                    "AND LEN(LTRIM(RTRIM(COALESCE([OtherClassificationDetail], '')))) > 0))");
                table.HasCheckConstraint("CK_Equipments_Status", "[Status] BETWEEN 0 AND 2");
                table.HasCheckConstraint("CK_Equipments_UsefulLife", "[UsefulLifeYears] IS NULL OR [UsefulLifeYears] >= 0");
            });
            modelBuilder.Entity<EquipmentClassificationDecision>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_EquipmentClassificationDecisions_Status", "[ReviewStatus] IN (0, 1, 2)");
                table.HasCheckConstraint(
                    "CK_EquipmentClassificationDecisions_Dates",
                    "[EffectiveTo] IS NULL OR [EffectiveFrom] IS NULL OR [EffectiveTo] > [EffectiveFrom]");
                table.HasCheckConstraint(
                    "CK_EquipmentClassificationDecisions_Confirmed",
                    "[ReviewStatus] <> 2 OR (" +
                    "[GeneralStatus] IS NOT NULL AND [DecisionDate] IS NOT NULL " +
                    "AND LEN(LTRIM(RTRIM(COALESCE([EvidenceReference], '')))) > 0 " +
                    "AND LEN(LTRIM(RTRIM(COALESCE([ResponsibleSnapshot], '')))) > 0 " +
                    "AND (([Category] = 0 AND [TypeClassification] IS NOT NULL AND [UtensilType] IS NULL " +
                    "AND ([TypeClassification] <> 7 OR LEN(LTRIM(RTRIM(COALESCE([OtherDetail], '')))) > 0)) " +
                    "OR ([Category] = 1 AND [TypeClassification] IS NULL AND [UtensilType] BETWEEN 1 AND 11 " +
                    "AND ([UtensilType] <> 11 OR LEN(LTRIM(RTRIM(COALESCE([OtherDetail], '')))) > 0)) " +
                    "OR ([Category] = 2 AND [TypeClassification] IS NULL AND [UtensilType] IS NULL " +
                    "AND LEN(LTRIM(RTRIM(COALESCE([OtherDetail], '')))) > 0)))");
            });
            // Operación de laboratorios (L-3/L-5): borrado lógico y sin cascadas sobre maestros ni equipos.
            modelBuilder.Entity<Planning>().HasQueryFilter(r => !r.IsDeleted);
            modelBuilder.Entity<L5Incident>().HasQueryFilter(i => !i.IsDeleted);
            modelBuilder.Entity<PlanningRequirement>().HasQueryFilter(d => !d.Planning.IsDeleted);
            modelBuilder.Entity<Planning>().HasOne(r => r.Subject).WithMany().HasForeignKey(r => r.SubjectId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().HasOne(r => r.Group).WithMany().HasForeignKey(r => r.GroupId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().HasOne(r => r.Teacher).WithMany().HasForeignKey(r => r.TeacherId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().HasOne(r => r.TeacherPerson).WithMany().HasForeignKey(r => r.TeacherPersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().HasOne(r => r.Laboratory).WithMany().HasForeignKey(r => r.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PlanningRequirement>().HasOne(d => d.EquipmentUnit).WithMany().HasForeignKey(d => d.EquipmentUnitId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<L5Incident>().HasOne(i => i.EquipmentUnit).WithMany().HasForeignKey(i => i.EquipmentUnitId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<L5Incident>().HasOne(i => i.Planning).WithMany(r => r.Incidents).HasForeignKey(i => i.PlanningId).OnDelete(DeleteBehavior.Restrict);

            // Circuito L-3 por artículo (V4): planificación -> salida -> devolución -> L-5.
            modelBuilder.Entity<Planning>().HasIndex(r => r.Code).IsUnique().HasFilter("[Code] IS NOT NULL");
            modelBuilder.Entity<Planning>().HasOne(r => r.Management).WithMany().HasForeignKey(r => r.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().HasOne(r => r.PracticeSchedule).WithMany().HasForeignKey(r => r.PracticeScheduleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().HasOne(r => r.Campus).WithMany().HasForeignKey(r => r.CampusId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().HasOne(r => r.CourseGroup).WithMany().HasForeignKey(r => r.CourseGroupId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().Property(r => r.AllLaboratories).HasDefaultValue(false);
            modelBuilder.Entity<Planning>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_Plannings_Status", "[Status] IN (N'Planificada', N'Aprobada', N'Finalizada', N'Cancelada', N'Reprogramada', N'PendienteReposicion', N'Repuesta', N'Solicitada', N'Observada', N'Rechazada')");
                t.HasCheckConstraint("CK_Plannings_Periods", "([StartPeriodId] IS NULL AND [PeriodCount] IS NULL) OR ([StartPeriodId] IS NOT NULL AND [PeriodCount] BETWEEN 1 AND 12)");
            });
            modelBuilder.Entity<Planning>().HasOne(r => r.StartPeriod).WithMany().HasForeignKey(r => r.StartPeriodId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Planning>().HasIndex(r => new { r.LaboratoryId, r.ScheduledDate });
            modelBuilder.Entity<Planning>().HasIndex(r => new { r.TeacherPersonId, r.ScheduledDate });
            modelBuilder.Entity<PlanningRequirement>().HasIndex(d => d.Code).IsUnique().HasFilter("[Code] IS NOT NULL");
            modelBuilder.Entity<PlanningRequirement>().HasOne(d => d.Article).WithMany().HasForeignKey(d => d.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PlanningRequirement>().HasOne(d => d.Planning).WithMany(p => p.Requirements).HasForeignKey(d => d.PlanningId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PlanningRequirement>().ToTable(t =>
                t.HasCheckConstraint("CK_PlanningRequirements_RequestedQuantity", "[RequestedQuantity] IS NULL OR [RequestedQuantity] >= 0"));

            // Solicitudes L-3 históricas del Excel sin fecha de práctica (solo lectura; no son Plannings).
            modelBuilder.Entity<UndatedL3Request>().HasIndex(r => r.Code).IsUnique();
            modelBuilder.Entity<UndatedL3Request>().HasOne(r => r.Management).WithMany().HasForeignKey(r => r.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<UndatedL3Request>().HasOne(r => r.Laboratory).WithMany().HasForeignKey(r => r.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<UndatedL3Request>().HasOne(r => r.Person).WithMany().HasForeignKey(r => r.TeacherPersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<UndatedL3Request>().HasOne(r => r.Subject).WithMany().HasForeignKey(r => r.SubjectId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<UndatedL3Request>().Property(r => r.AllLaboratories).HasDefaultValue(false);
            modelBuilder.Entity<UndatedL3RequestLine>().HasOne(l => l.UndatedL3Request).WithMany(r => r.Lines).HasForeignKey(l => l.UndatedL3RequestId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<UndatedL3RequestLine>().HasOne(l => l.Article).WithMany().HasForeignKey(l => l.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<UndatedL3RequestLine>().HasOne(l => l.EquipmentUnit).WithMany().HasForeignKey(l => l.EquipmentUnitId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<UndatedL3RequestLine>().Property(l => l.RequestedQuantity).HasPrecision(18, 3);
            modelBuilder.Entity<Departure>().HasIndex(d => d.Code).IsUnique().HasFilter("[Code] IS NOT NULL");
            modelBuilder.Entity<Departure>().HasOne(d => d.Planning).WithMany(p => p.Departures).HasForeignKey(d => d.PlanningId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DepartureItem>().HasIndex(i => i.Code).IsUnique().HasFilter("[Code] IS NOT NULL");
            modelBuilder.Entity<DepartureItem>().HasOne(i => i.MeasurementUnit).WithMany().HasForeignKey(i => i.MeasurementUnitId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DepartureReturn>().HasQueryFilter(r => r.Departure!.Status != LoanStatus.Cancelled);
            modelBuilder.Entity<DepartureReturn>().HasIndex(r => r.Code).IsUnique();
            modelBuilder.Entity<DepartureReturn>().HasOne(r => r.Departure).WithMany(d => d.Returns).HasForeignKey(r => r.DepartureId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DepartureReturn>().HasOne(r => r.ResponsiblePerson).WithMany().HasForeignKey(r => r.ResponsiblePersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DepartureReturn>().ToTable(t => t.HasCheckConstraint("CK_DepartureReturns_Status", "[Status] IN (0, 1, 2, 9)"));
            modelBuilder.Entity<DepartureReturnItem>().HasQueryFilter(i => !i.DepartureItem!.IsRemoved);
            modelBuilder.Entity<DepartureReturnItem>().HasIndex(i => i.Code).IsUnique();
            modelBuilder.Entity<DepartureReturnItem>().HasOne(i => i.DepartureReturn).WithMany(r => r.Items).HasForeignKey(i => i.DepartureReturnId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DepartureReturnItem>().HasOne(i => i.DepartureItem).WithMany().HasForeignKey(i => i.DepartureItemId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DepartureReturnItem>().ToTable(t => t.HasCheckConstraint("CK_DepartureReturnItems_Quantity", "[ReturnedQuantity] >= 0"));
            modelBuilder.Entity<L5Incident>().HasOne(i => i.Article).WithMany().HasForeignKey(i => i.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<L5Incident>().ToTable(t =>
                t.HasCheckConstraint("CK_L5Incidents_Target", "[EquipmentUnitId] IS NOT NULL OR [ArticleId] IS NOT NULL"));
            // Calendario académico por gestión: semanas lunes-sábado, días habilitados/suspendidos y reposiciones de día.
            modelBuilder.Entity<AcademicWeek>().HasOne(w => w.Management).WithMany(m => m.AcademicWeeks).HasForeignKey(w => w.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<AcademicWeek>().HasIndex(w => new { w.ManagementId, w.Number }).IsUnique();
            modelBuilder.Entity<AcademicWeek>().HasIndex(w => new { w.ManagementId, w.StartDate }).IsUnique();
            modelBuilder.Entity<AcademicDay>().HasOne(d => d.AcademicWeek).WithMany(w => w.Days).HasForeignKey(d => d.AcademicWeekId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<AcademicDay>().HasIndex(d => new { d.AcademicWeekId, d.Date }).IsUnique();
            modelBuilder.Entity<AcademicDay>().HasIndex(d => d.Date);
            modelBuilder.Entity<AcademicDay>().HasOne(d => d.DayRecovery).WithMany().HasForeignKey(d => d.DayRecoveryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<AcademicDay>().ToTable(t => t.HasCheckConstraint("CK_AcademicDays_Status", "[Status] IN (0, 1)"));
            modelBuilder.Entity<Planning>().HasOne(r => r.AcademicWeekRef).WithMany().HasForeignKey(r => r.AcademicWeekId).OnDelete(DeleteBehavior.Restrict);

            // Catálogo fijo de periodos de clase (50 minutos, igual de lunes a sábado).
            modelBuilder.Entity<ClassPeriod>().HasIndex(p => p.Order).IsUnique();
            modelBuilder.Entity<ClassPeriod>().ToTable(t => t.HasCheckConstraint("CK_ClassPeriods_Times", "[EndTime] > [StartTime]"));
            modelBuilder.Entity<ClassPeriod>().HasData(
                new ClassPeriod { Id = 1, Order = 1, StartTime = new TimeSpan(7, 35, 0), EndTime = new TimeSpan(8, 25, 0) },
                new ClassPeriod { Id = 2, Order = 2, StartTime = new TimeSpan(8, 35, 0), EndTime = new TimeSpan(9, 25, 0) },
                new ClassPeriod { Id = 3, Order = 3, StartTime = new TimeSpan(9, 25, 0), EndTime = new TimeSpan(10, 15, 0) },
                new ClassPeriod { Id = 4, Order = 4, StartTime = new TimeSpan(10, 25, 0), EndTime = new TimeSpan(11, 15, 0) },
                new ClassPeriod { Id = 5, Order = 5, StartTime = new TimeSpan(11, 15, 0), EndTime = new TimeSpan(12, 5, 0) },
                new ClassPeriod { Id = 6, Order = 6, StartTime = new TimeSpan(12, 15, 0), EndTime = new TimeSpan(13, 5, 0) },
                new ClassPeriod { Id = 7, Order = 7, StartTime = new TimeSpan(13, 5, 0), EndTime = new TimeSpan(13, 55, 0) },
                new ClassPeriod { Id = 8, Order = 8, StartTime = new TimeSpan(14, 5, 0), EndTime = new TimeSpan(14, 55, 0) },
                new ClassPeriod { Id = 9, Order = 9, StartTime = new TimeSpan(14, 55, 0), EndTime = new TimeSpan(15, 45, 0) },
                new ClassPeriod { Id = 10, Order = 10, StartTime = new TimeSpan(15, 55, 0), EndTime = new TimeSpan(16, 45, 0) },
                new ClassPeriod { Id = 11, Order = 11, StartTime = new TimeSpan(16, 45, 0), EndTime = new TimeSpan(17, 35, 0) },
                new ClassPeriod { Id = 12, Order = 12, StartTime = new TimeSpan(17, 45, 0), EndTime = new TimeSpan(18, 35, 0) }
            );

            // Reprogramaciones individuales y reposiciones de día completo.
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.OriginPlanning).WithMany().HasForeignKey(r => r.OriginPlanningId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.DestinationPlanning).WithMany().HasForeignKey(r => r.DestinationPlanningId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.OriginStartPeriod).WithMany().HasForeignKey(r => r.OriginStartPeriodId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.OriginLaboratory).WithMany().HasForeignKey(r => r.OriginLaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.OriginTeacherPerson).WithMany().HasForeignKey(r => r.OriginTeacherPersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.DestinationStartPeriod).WithMany().HasForeignKey(r => r.DestinationStartPeriodId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.DestinationLaboratory).WithMany().HasForeignKey(r => r.DestinationLaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.DestinationTeacherPerson).WithMany().HasForeignKey(r => r.DestinationTeacherPersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasOne(r => r.DayRecovery).WithMany(d => d.Reschedulings).HasForeignKey(r => r.DayRecoveryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Rescheduling>().HasIndex(r => r.OriginPlanningId).IsUnique();
            modelBuilder.Entity<Rescheduling>().HasIndex(r => r.DestinationPlanningId).IsUnique();
            modelBuilder.Entity<Rescheduling>().HasIndex(r => r.DayRecoveryId);
            modelBuilder.Entity<Rescheduling>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_Reschedulings_DestinationPeriods", "[DestinationPeriodCount] BETWEEN 1 AND 12");
                t.HasCheckConstraint("CK_Reschedulings_DistinctPlannings", "[OriginPlanningId] <> [DestinationPlanningId]");
            });
            modelBuilder.Entity<DayRecovery>().HasOne(d => d.Management).WithMany().HasForeignKey(d => d.ManagementId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<DayRecovery>().HasIndex(d => new { d.ManagementId, d.Date }).IsUnique();
            modelBuilder.Entity<DayRecovery>().ToTable(t => t.HasCheckConstraint("CK_DayRecoveries_Status", "[Status] IN (0, 1)"));

            modelBuilder.Entity<User>().ToTable("Users", table =>
            {
                table.HasCheckConstraint("CK_Users_Role", "[Role] IN (1, 2, 3, 4, 5, 99)");
                // Un docente siempre está vinculado a su persona del catálogo.
                table.HasCheckConstraint("CK_Users_TeacherPerson", "[Role] <> 4 OR [PersonId] IS NOT NULL");
                table.HasCheckConstraint("CK_Users_Status", "[Status] BETWEEN 0 AND 2");
            });
            // Usuario ↔ persona: como máximo una cuenta por persona del catálogo.
            modelBuilder.Entity<User>().HasOne(u => u.Person).WithMany().HasForeignKey(u => u.PersonId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<User>().HasIndex(u => u.PersonId).IsUnique().HasFilter("[PersonId] IS NOT NULL");

            // Historial de solicitudes docentes (PlanningReviews / PlanningReviewLines).
            modelBuilder.Entity<PlanningReview>().HasOne(r => r.Planning).WithMany(p => p.Reviews).HasForeignKey(r => r.PlanningId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PlanningReview>().HasOne(r => r.User).WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PlanningReview>().HasIndex(r => new { r.PlanningId, r.CreatedDate });
            // 1–7: solicitud docente; 8–11: cambio de material de una práctica aprobada (migración WidenPlanningReviewActions).
            modelBuilder.Entity<PlanningReview>().ToTable(t => t.HasCheckConstraint("CK_PlanningReviews_Action", "[Action] BETWEEN 1 AND 11"));
            modelBuilder.Entity<PlanningReviewLine>().HasOne(l => l.PlanningReview).WithMany(r => r.Lines).HasForeignKey(l => l.PlanningReviewId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PlanningReviewLine>().HasOne(l => l.Article).WithMany().HasForeignKey(l => l.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PlanningReviewLine>().HasIndex(l => new { l.PlanningReviewId, l.ArticleId }).IsUnique();
            modelBuilder.Entity<PlanningReviewLine>().ToTable(t => t.HasCheckConstraint("CK_PlanningReviewLines_Quantities",
                "([PreviousQuantity] IS NULL OR [PreviousQuantity] >= 0) AND ([NewQuantity] IS NULL OR [NewQuantity] >= 0) AND ([PreviousQuantity] IS NOT NULL OR [NewQuantity] IS NOT NULL)"));
            // Asignación de origen por línea al aprobar (V13: SolicitudL3Asignaciones) y origen por ítem de la salida.
            modelBuilder.Entity<PlanningAssignment>().HasOne(a => a.PlanningRequirement).WithMany(r => r.Assignments).HasForeignKey(a => a.PlanningRequirementId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PlanningAssignment>().HasOne(a => a.Laboratory).WithMany().HasForeignKey(a => a.LaboratoryId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PlanningAssignment>().HasIndex(a => new { a.PlanningRequirementId, a.LaboratoryId }).IsUnique();
            modelBuilder.Entity<PlanningAssignment>().HasQueryFilter(a => !a.PlanningRequirement!.Planning.IsDeleted);
            modelBuilder.Entity<PlanningAssignment>().ToTable(t => t.HasCheckConstraint("CK_PlanningAssignments_Quantity", "[Quantity] > 0"));
            // Reparto de material por práctica y periodo (27/11/2026): no toca lo pedido; se reemplaza con borrado lógico.
            modelBuilder.Entity<MaterialAllocation>().HasOne(a => a.Planning).WithMany().HasForeignKey(a => a.PlanningId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaterialAllocation>().HasOne(a => a.Article).WithMany().HasForeignKey(a => a.ArticleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaterialAllocation>().HasOne(a => a.ClassPeriod).WithMany().HasForeignKey(a => a.ClassPeriodId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaterialAllocation>().HasIndex(a => new { a.PlanningId, a.ArticleId, a.IsDeleted });
            modelBuilder.Entity<MaterialAllocation>().HasQueryFilter(a => !a.Planning!.IsDeleted);
            modelBuilder.Entity<MaterialAllocation>().ToTable(t => t.HasCheckConstraint("CK_MaterialAllocations_Quantity", "[Quantity] >= 0"));
            modelBuilder.Entity<DepartureItem>().HasOne(i => i.OriginLaboratory).WithMany().HasForeignKey(i => i.OriginLaboratoryId).OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Person>().ToTable("People", table =>
            {
                table.HasCheckConstraint("CK_People_Status", "[Status] BETWEEN 0 AND 2");
                table.HasCheckConstraint("CK_People_Category", "[Category] IN (1, 2, 3, 4, 5, 99)");
            });
            modelBuilder.Entity<Laboratory>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_Laboratories_Status", "[Status] BETWEEN 0 AND 2");
                table.HasCheckConstraint("CK_Laboratories_Capacity", "[Capacity] IS NULL OR [Capacity] > 0");
            });
            modelBuilder.Entity<Faculty>().ToTable(table => table.HasCheckConstraint("CK_Faculties_Status", "[Status] BETWEEN 0 AND 2"));
            modelBuilder.Entity<Career>().ToTable(table => table.HasCheckConstraint("CK_Careers_Status", "[Status] BETWEEN 0 AND 2"));
            modelBuilder.Entity<Country>().ToTable(table => table.HasCheckConstraint("CK_Countries_Status", "[Status] BETWEEN 0 AND 2"));
            modelBuilder.Entity<City>().ToTable(table => table.HasCheckConstraint("CK_Cities_Status", "[Status] BETWEEN 0 AND 2"));
            modelBuilder.Entity<Intern>().ToTable("Interns", table => table.HasCheckConstraint("CK_Interns_Status", "[InternStatus] BETWEEN 0 AND 2"));
            modelBuilder.Entity<Extern>().ToTable("Externs", table => table.HasCheckConstraint("CK_Externs_Status", "[ExternStatus] BETWEEN 0 AND 2"));
            modelBuilder.Entity<Departure>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_Departures_Type", "[Type] IN (1, 2, 3, 4, 5)");
                table.HasCheckConstraint("CK_Departures_Status", "[Status] IN (0, 1, 2, 99)");
            });
            modelBuilder.Entity<DepartureItem>().ToTable(table =>
            {
                table.HasCheckConstraint(
                    "CK_DepartureItems_ExactlyOneReference",
                    "CASE WHEN [EquipmentUnitId] IS NULL THEN 0 ELSE 1 END + CASE WHEN [ArticleId] IS NULL THEN 0 ELSE 1 END = 1");
                table.HasCheckConstraint("CK_DepartureItems_Quantity", "[Quantity] IS NULL OR [Quantity] > 0");
                table.HasCheckConstraint("CK_DepartureItems_ReturnedQuantity",
                    "[ReturnedQuantity] IS NULL OR ([ReturnedQuantity] >= 0 AND ([Quantity] IS NULL OR [ReturnedQuantity] <= [Quantity]))");
            });
            modelBuilder.Entity<Article>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_Articles_Status", "[Status] BETWEEN 0 AND 2");
                table.HasCheckConstraint("CK_Articles_ReviewStatus", "[ReviewStatus] IN (0, 9)");
            });
            modelBuilder.Entity<RequestEquipmentUnit>().ToTable(table => table.HasCheckConstraint(
                "CK_RequestEquipmentUnits_Activation",
                "(([IsActive] = 1 AND [DeactivatedDate] IS NULL) OR ([IsActive] = 0 AND [DeactivatedDate] IS NOT NULL)) AND ([IsLegacyPrimary] = 0 OR [IsActive] = 1)"));
            modelBuilder.Entity<MaintenanceRequest>().ToTable(table => table.HasCheckConstraint(
                "CK_MaintenanceRequests_Activation",
                "(([IsActive] = 1 AND [DeactivatedDate] IS NULL) OR ([IsActive] = 0 AND [DeactivatedDate] IS NOT NULL)) AND ([IsLegacyPrimary] = 0 OR [IsActive] = 1)"));
            modelBuilder.Entity<ImportSourceRow>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_ImportSourceRows_SourceRow", "[SourceRowNumber] > 0");
                table.HasCheckConstraint("CK_ImportSourceRows_MigrationStatus", "[MigrationStatus] IN (0, 1, 2, 3, 99)");
                table.HasCheckConstraint("CK_ImportSourceRows_ReconciliationStatus", "[ReconciliationStatus] BETWEEN 0 AND 6");
            });
            modelBuilder.Entity<EquipmentStateHistory>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_EquipmentStateHistories_Status", "[Status] IN (0, 1, 2, 3, 4, 5, 6, 10, 98, 99)");
                table.HasCheckConstraint("CK_EquipmentStateHistories_Dates", "[EndDate] IS NULL OR [EndDate] >= [StartDate]");
            });
            modelBuilder.Entity<MaintenancePlan>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_MaintenancePlans_ServiceType", "[ServiceType] IS NULL OR [ServiceType] IN (0, 1)");
                table.HasCheckConstraint("CK_MaintenancePlans_MaintenanceType", "[MaintenanceType] IS NULL OR [MaintenanceType] IN (1, 2, 3, 4, 5, 9, 99)");
                table.HasCheckConstraint("CK_MaintenancePlans_Status", "[Status] IS NULL OR [Status] IN (0, 1, 2, 3, 99)");
                table.HasCheckConstraint("CK_MaintenancePlans_Times", "([EstimatedTime] IS NULL OR [EstimatedTime] >= 0) AND ([ActualTime] IS NULL OR [ActualTime] >= 0)");
            });
            modelBuilder.Entity<MaintenanceParticipant>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_MaintenanceParticipants_Role", "[Role] IN (1, 2, 3, 4)");
                table.HasCheckConstraint("CK_MaintenanceParticipants_PrimaryRole", "[IsPrimary] = 0 OR [Role] = 1");
                table.HasCheckConstraint("CK_MaintenanceParticipants_Dates", "[UnassignedAt] IS NULL OR [UnassignedAt] >= [AssignedAt]");
            });
            modelBuilder.Entity<PersonRoleAssignment>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_PersonRoleAssignments_Role", "[Role] IN (1, 2, 3, 4, 5, 6, 7, 8, 99)");
                table.HasCheckConstraint("CK_PersonRoleAssignments_Dates", "[ValidTo] IS NULL OR [ValidTo] >= [ValidFrom]");
            });
            modelBuilder.Entity<ImportBatch>().ToTable(table => table.HasCheckConstraint(
                "CK_ImportBatches_Status", "[Status] IN (0, 1, 2, 99)"));
            modelBuilder.Entity<DataQualityIssue>().ToTable(table =>
            {
                table.HasCheckConstraint("CK_DataQualityIssues_Severity", "[Severity] BETWEEN 0 AND 3");
                table.HasCheckConstraint("CK_DataQualityIssues_Status", "[Status] BETWEEN 0 AND 3");
                table.HasCheckConstraint("CK_DataQualityIssues_SourceRow", "[SourceRowNumber] IS NULL OR [SourceRowNumber] > 0");
            });
            
            modelBuilder.Entity<VerificationCheckResult>()
                .HasOne(r => r.Verification).WithMany(v => v.CheckResults)
                .HasForeignKey(r => r.VerificationId).OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<VerificationCheckResult>()
                .HasOne(r => r.CheckItem).WithMany(c => c.Results)
                .HasForeignKey(r => r.CheckItemId).OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<VerificationCheckItem>().HasData(
                new VerificationCheckItem { Id = 1,  Name = "Desconexión del cable de la alimentación eléctrica para mantenimiento preventivo/correctivo 12 horas antes.", Category = "Seguridad",      Order = 1,  IsActive = true },
                new VerificationCheckItem { Id = 2,  Name = "Limpieza y desinfección interna con productos no abrasivos.",                                 Category = "Higiene",        Order = 2,  IsActive = true },
                new VerificationCheckItem { Id = 3,  Name = "Limpieza externa de condensador, serpentín, evaporador y retiro de polvo y grasas adheridas.",          Category = "Higiene",        Order = 3,  IsActive = true },
                new VerificationCheckItem { Id = 4,  Name = "Verificación de presión del refrigerante.",                                                   Category = "Refrigeración",  Order = 4,  IsActive = true },
                new VerificationCheckItem { Id = 5,  Name = "Revisión de fugas y/o microfugas en serpentín.",                                             Category = "Refrigeración",  Order = 5,  IsActive = true },
                new VerificationCheckItem { Id = 6,  Name = "Revisión de formaciones de hielo y condensaciones superficiales no esporádicas.",             Category = "Refrigeración",  Order = 6,  IsActive = true },
                new VerificationCheckItem { Id = 7,  Name = "Control de temperatura y termostatos según norma.",                                          Category = "Control",        Order = 7,  IsActive = true },
                new VerificationCheckItem { Id = 8,  Name = "Revisión de puertas y sellos de goma (empaques).",                                           Category = "Mecánica",       Order = 8,  IsActive = true },
                new VerificationCheckItem { Id = 9,  Name = "Limpieza de drenajes de deshielo.",                                                          Category = "Higiene",        Order = 9,  IsActive = true },
                new VerificationCheckItem { Id = 10, Name = "Verificación del funcionamiento de ventiladores.",                                            Category = "Mecánica",       Order = 10, IsActive = true },
                new VerificationCheckItem { Id = 11, Name = "Mantenimiento eléctrico: inspección de cableado, terminales, protecciones eléctricas, etc.",       Category = "Eléctrico",      Order = 11, IsActive = true },
                new VerificationCheckItem { Id = 12, Name = "Lubricación de partes móviles.",                                                              Category = "Mecánica",       Order = 12, IsActive = true },
                new VerificationCheckItem { Id = 13, Name = "Mantenimiento con personal externo capacitado.",                                              Category = "Gestión",        Order = 13, IsActive = true }
            );
        }
    }
}
