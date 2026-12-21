using CoreOne.Identity.Attributes;
using CoreOne.Identity.Contracts;
using CoreOne.ModelPatch.Abstract.Attributes;
using CoreOne.ModelPatch.Extensions;
using CoreOne.ModelPatch.Models;
using CoreOne.ModelPatch.Plugins;
using CoreOne.ModelPatch.Services;
using CoreOne.ModelPatch.Tenants;
using CoreOne.ModelPatch.Tenants.Plugins;
using CoreOne.ModelPatch.Tenants.Services;
using CoreOne.ModelPatch.Test.Data;
using CoreOne.ModelPatch.Test.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CoreOne.ModelPatch.Test;

[TestClass]
public class HardeningTests
{
    private readonly SToken _token = SToken.Create();

    #region Workstream A: Metadata, Options, Expressions, JSON

    [TestMethod]
    public void ModelContext_ConventionKeyWithoutKeyAttribute_IsDiscoveredAndValid()
    {
        var context = new ModelContext(typeof(ConventionKeyEntity));

        Assert.IsTrue(context.IsValid);
        Assert.IsTrue(context.Keys.Any(group => group.Any(k => k.IsPrimaryKey && k.Name == nameof(ConventionKeyEntity.Id))));
    }

    [TestMethod]
    public void ModelContext_KeylessType_IsInvalid()
    {
        var context = new ModelContext(typeof(KeylessEntity));

        Assert.IsFalse(context.IsValid);
        Assert.AreEqual(0, context.Keys.Count);
    }

    [TestMethod]
    public void ModelContext_EqualsAndGetHashCode_AreConsistentAcrossLinks()
    {
        var first = new ModelContext(typeof(Blog));
        var second = new ModelContext(typeof(Blog), new ModelLink([new ModelKey("Id", true)], "BlogId"));

        Assert.AreEqual(first, second);
        Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
    }

    [TestMethod]
    public async Task Patch_NullableKeyProperty_CreatesAndUpdatesWithoutExpressionTypeError()
    {
        var services = BuildServices();
        await using var db = CreateHardeningDb();
        var service = new DataModelService<HardeningDbContext>(services, db);
        var id = Guid.NewGuid();

        var create = await service.Patch(new Delta<NullableKeyEntity> {
            [nameof(NullableKeyEntity.Id)] = id,
            [nameof(NullableKeyEntity.Name)] = "Initial"
        }, _token);
        Assert.IsTrue(create.Success, create.Message);

        var update = await service.Patch(new Delta<NullableKeyEntity> {
            [nameof(NullableKeyEntity.Id)] = id,
            [nameof(NullableKeyEntity.Name)] = "Updated"
        }, _token);
        Assert.IsTrue(update.Success, update.Message);
        Assert.AreEqual("Updated", (await db.NullableKeyEntities.SingleAsync(p => p.Id == id, _token)).Name);
    }

    [TestMethod]
    public void ToDelta_IgnoresNullsAndCircularReferences()
    {
        var parent = new CircularParent { Id = Guid.NewGuid(), Name = "Root", Description = null };
        parent.Child = new CircularChild { Id = Guid.NewGuid(), Parent = parent };

        var delta = parent.ToDelta();

        Assert.IsTrue(delta.ContainsKey(nameof(CircularParent.Name)));
        Assert.IsFalse(delta.ContainsKey(nameof(CircularParent.Description)));
    }

    [TestMethod]
    public void ToDelta_IncludedExpressions_RespectsJsonPropertyName()
    {
        var entity = new JsonKeyEntity { Id = Guid.NewGuid(), Title = "Hello", Secret = "Hidden" };

        var delta = ((object)entity).ToDelta<JsonKeyEntity>(p => p.Id, p => p.Title);

        Assert.IsTrue(delta.ContainsKey("entity_id"));
        Assert.IsTrue(delta.ContainsKey("title_name"));
        Assert.IsFalse(delta.ContainsKey("Secret"));
    }

    [TestMethod]
    public void ToDelta_EmptyAllowList_ClearsDelta()
    {
        var entity = new Blog { BlogId = Guid.NewGuid(), Name = "Test" };

        var delta = ((object)entity).ToDelta<Blog>(Array.Empty<string>());

        Assert.AreEqual(0, delta.Count);
    }

    #endregion

    #region Workstream B: TransactionState & DataModelService

    [TestMethod]
    public async Task TransactionState_CommitFailure_ReturnsFailedResultInsteadOfSwallowing()
    {
        await using var state = new TransactionState(new FailingCommitTransaction());

        var result = await state.Commit(_token);

        Assert.IsFalse(result.Success);
        Assert.IsTrue(state.IsDisposed);
    }

    [TestMethod]
    public async Task DataModelService_NonGuidPrimaryKey_SetsKeyAndInjectsForeignKeyIntoChildren()
    {
        var services = BuildServices();
        await using var db = CreateHardeningDb();
        var service = new DataModelService<HardeningDbContext>(services, db);

        var delta = new Delta<IntKeyParent> {
            [nameof(IntKeyParent.Id)] = 42,
            [nameof(IntKeyParent.Name)] = "Parent 42",
            [nameof(IntKeyParent.Items)] = Newtonsoft.Json.Linq.JArray.FromObject(new[] {
                new { Id = 101, Label = "Child A" }
            })
        };

        var result = await service.Patch(delta, _token);

        Assert.IsTrue(result.Success, result.Message);
        var parent = await db.IntParents.FirstOrDefaultAsync(p => p.Id == 42, _token);
        var child = await db.IntChildren.FirstOrDefaultAsync(p => p.Id == 101, _token);
        Assert.IsNotNull(parent);
        Assert.IsNotNull(child);
        Assert.AreEqual(42, child.IntKeyParentId);
    }

    [TestMethod]
    public async Task DataModelService_JsonMappedPrimaryKey_PreservesCallerKeyOnCreate()
    {
        var services = BuildServices(o => o.UseNewtonsoftJsonPropertyNames());
        await using var db = CreateHardeningDb();
        var service = new DataModelService<HardeningDbContext>(services, db);
        var expectedId = Guid.NewGuid();

        var delta = new Delta<JsonKeyEntity> {
            ["entity_id"] = expectedId,
            ["title_name"] = "Mapped PK"
        };

        var result = await service.Patch(delta, _token);

        Assert.IsTrue(result.Success, result.Message);
        var saved = await db.JsonEntities.FirstOrDefaultAsync(p => p.Id == expectedId, _token);
        Assert.IsNotNull(saved);
        Assert.AreEqual("Mapped PK", saved.Title);
    }

    [TestMethod]
    public async Task DataModelService_SameBatchDuplicate_MergesPatchAndProcessesChildren()
    {
        var services = BuildServices();
        await using var db = CreateHardeningDb();
        var service = new DataModelService<HardeningDbContext>(services, db);

        var batch = new DeltaCollection<IntKeyParent> {
            new() { [nameof(IntKeyParent.Id)] = 7, [nameof(IntKeyParent.Name)] = "Initial" },
            new() {
                [nameof(IntKeyParent.Id)] = 7,
                [nameof(IntKeyParent.Name)] = "Merged",
                [nameof(IntKeyParent.Items)] = Newtonsoft.Json.Linq.JArray.FromObject(new[] {
                    new { Id = 701, Label = "Merged Child" }
                })
            }
        };

        var result = await service.Patch(batch, _token);

        Assert.IsTrue(result.Success, result.Message);
        var savedParent = await db.IntParents.SingleAsync(p => p.Id == 7, _token);
        var savedChild = await db.IntChildren.SingleAsync(p => p.Id == 701, _token);
        Assert.AreEqual("Merged", savedParent.Name);
        Assert.AreEqual(7, savedChild.IntKeyParentId);
    }

    #endregion

    #region Workstream C: Plugins

    [TestMethod]
    public async Task PatchPluginProvider_ExcludePlugins_SkipsConfiguredPluginTypes()
    {
        var options = Options.Create(new ModelOptions {
            StrictPropertyMatching = true,
            ExcludePlugins = [typeof(StrictPropertyValidationPlugin)]
        });
        var provider = new PatchPluginProvider(
            [new StrictPropertyValidationPlugin(options)],
            [],
            options,
            NullLogger<PatchPluginProvider>.Instance);

        var context = new ModelProcessContext(typeof(Blog), new Delta { ["UnknownField"] = "value" }, new Blog(), CrudType.Created);
        var result = await provider.ExecutePrePatchPluginsAsync(context, _token);

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task ConcurrencyTokenValidationPlugin_SkipsValidationOnCreate_WhenTokenRequired()
    {
        var options = Options.Create(new ModelOptions {
            ValidateConcurrencyTokens = true,
            RequireConcurrencyTokenForUpdates = true
        });
        var plugin = new ConcurrencyTokenValidationPlugin(options);
        var context = new ModelProcessContext(typeof(VersionedBlog), new Delta { ["Name"] = "New" }, new VersionedBlog(), CrudType.Created);

        var result = await plugin.Execute(context, _token);

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task ConcurrencyTokenValidationPlugin_InvalidBase64Token_ReturnsFailWithoutThrowing()
    {
        var options = Options.Create(new ModelOptions { ValidateConcurrencyTokens = true });
        var plugin = new ConcurrencyTokenValidationPlugin(options);
        var existing = new VersionedBlog { Id = Guid.NewGuid(), Name = "Existing", RowVersion = [1, 2, 3] };
        var delta = new Delta { [nameof(VersionedBlog.RowVersion)] = "not-valid-base64!!!" };
        var context = new ModelProcessContext(typeof(VersionedBlog), delta, existing, CrudType.Updated);

        var result = await plugin.Execute(context, _token);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Invalid concurrency token format");
    }

    [TestMethod]
    public async Task ModelAttributeValidationPlugin_AutoRegistered_HandlesRestrictedFieldsProperly()
    {
        var services = BuildServices(o => o.UseNewtonsoftJsonPropertyNames());
        await using var db = CreateHardeningDb();
        var service = new DataModelService<HardeningDbContext>(services, db);
        var id = Guid.NewGuid();

        // Create succeeds
        var create = await service.Patch(new Delta<RestrictedEntity> {
            [nameof(RestrictedEntity.Id)] = id,
            [nameof(RestrictedEntity.MutableField)] = "v1",
            ["silent_field"] = "original-silent",
            ["blocked_field"] = "original-blocked"
        }, _token);
        Assert.IsTrue(create.Success, create.Message);

        // Update omitting blocked_field succeeds, and silent_field (mapped name) is ignored
        var updateAllowed = await service.Patch(new Delta<RestrictedEntity> {
            [nameof(RestrictedEntity.Id)] = id,
            [nameof(RestrictedEntity.MutableField)] = "v2",
            ["silent_field"] = "should-be-ignored"
        }, _token);
        Assert.IsTrue(updateAllowed.Success, updateAllowed.Message);
        var entity = await db.RestrictedEntities.SingleAsync(p => p.Id == id, _token);
        Assert.AreEqual("v2", entity.MutableField);
        Assert.AreEqual("original-silent", entity.SilentField);

        // Update including blocked_field fails
        var updateBlocked = await service.Patch(new Delta<RestrictedEntity> {
            [nameof(RestrictedEntity.Id)] = id,
            ["blocked_field"] = "attempted-change"
        }, _token);
        Assert.IsFalse(updateBlocked.Success);
    }

    #endregion

    #region Workstream D: Tenants

    [TestMethod]
    public async Task TenantPrePatchPlugin_JsonMappedTenantKey_BlocksSpoofingAndInjectsPreferredName()
    {
        var tenantProvider = new StubTenantProvider("tenant-A");
        var modelOptions = Options.Create(new ModelOptions().UseNewtonsoftJsonPropertyNames());
        var plugin = new TenantPrePatchPlugin(tenantProvider, new TenantPluginOptions(), modelOptions, NullLogger<TenantPrePatchPlugin>.Instance);

        // Spoofed via JSON property name must be rejected
        var spoofDelta = new Delta { ["tenant_id"] = "tenant-B", ["Name"] = "Spoof" };
        var spoofCtx = new ModelProcessContext(typeof(JsonTenantEntity), spoofDelta, new JsonTenantEntity(), CrudType.Created);
        var spoofResult = await plugin.Execute(spoofCtx, _token);
        Assert.IsFalse(spoofResult.Success);

        // Missing tenant key injects using preferred JSON property name
        var injectDelta = new Delta { ["Name"] = "Clean" };
        var injectCtx = new ModelProcessContext(typeof(JsonTenantEntity), injectDelta, new JsonTenantEntity(), CrudType.Created);
        var injectResult = await plugin.Execute(injectCtx, _token);
        Assert.IsTrue(injectResult.Success);
        Assert.AreEqual("tenant-A", injectDelta["tenant_id"]);
    }

    [TestMethod]
    public async Task TenantPrePatchPlugin_MultiTenantEntityTypes_EnforcesWithoutTenantOwnedAttribute()
    {
        var tenantProvider = new StubTenantProvider("tenant-A");
        var tenantOptions = new TenantPluginOptions {
            MultiTenantEntityTypes = [typeof(ConfiguredMultiTenantEntity)]
        };
        var plugin = new TenantPrePatchPlugin(tenantProvider, tenantOptions, Options.Create(new ModelOptions()), NullLogger<TenantPrePatchPlugin>.Instance);

        var delta = new Delta { [nameof(ConfiguredMultiTenantEntity.TenantId)] = "tenant-B" };
        var ctx = new ModelProcessContext(typeof(ConfiguredMultiTenantEntity), delta, new ConfiguredMultiTenantEntity(), CrudType.Created);

        var result = await plugin.Execute(ctx, _token);

        Assert.IsFalse(result.Success);
    }

    [TestMethod]
    public async Task TenantPrePatchPlugin_FailOnTenantMismatchFalse_AppliesToIncomingDeltaMismatch()
    {
        var tenantProvider = new StubTenantProvider("tenant-A");
        var tenantOptions = new TenantPluginOptions { FailOnTenantMismatch = false };
        var plugin = new TenantPrePatchPlugin(tenantProvider, tenantOptions, Options.Create(new ModelOptions()), NullLogger<TenantPrePatchPlugin>.Instance);

        var delta = new Delta { ["tenant_id"] = "tenant-B" };
        var modelOptions = Options.Create(new ModelOptions().UseNewtonsoftJsonPropertyNames());
        var pluginWithJson = new TenantPrePatchPlugin(tenantProvider, tenantOptions, modelOptions, NullLogger<TenantPrePatchPlugin>.Instance);
        var ctx = new ModelProcessContext(typeof(JsonTenantEntity), delta, new JsonTenantEntity(), CrudType.Created);

        var result = await pluginWithJson.Execute(ctx, _token);

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task HttpContextTenantProvider_NewHeaderAndRouteValuesAccessors_Work()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Tenant-Id"] = "hdr-tenant";
        httpContext.Request.RouteValues["tenantId"] = "rt-tenant";
        var accessor = new HttpContextAccessor { HttpContext = httpContext };

        var headerProvider = new HttpContextTenantProvider(accessor, new TenantPluginOptions {
            TenantAccessor = new HeaderTenantAccessor("X-Tenant-Id")
        });
        var routeProvider = new HttpContextTenantProvider(accessor, new TenantPluginOptions {
            TenantAccessor = new RouteParameterTenantAccessor("tenantId")
        });

        Assert.AreEqual("hdr-tenant", await headerProvider.GetTenantKey());
        Assert.AreEqual("rt-tenant", await routeProvider.GetTenantKey());
    }

    [TestMethod]
    public async Task Patch_PartialUpdateWithOmittedNullableUniqueIndex_DoesNotCollideWithNullRow()
    {
        using var db = CreateHardeningDb();
        var services = BuildServices();
        var service = new DataModelService<HardeningDbContext>(services, db);

        var idA = Guid.NewGuid();
        var idB = Guid.NewGuid();
        db.UniqueEmailEntities.AddRange(
            new UniqueEmailEntity { Id = idA, Email = null, Name = "Alice" },
            new UniqueEmailEntity { Id = idB, Email = "bob@example.com", Name = "Bob" });
        await db.SaveChangesAsync(_token);

        var delta = new Delta<UniqueEmailEntity> {
            [nameof(UniqueEmailEntity.Id)] = idB,
            [nameof(UniqueEmailEntity.Name)] = "Bobby"
        };

        var result = await service.Patch(delta, _token);

        Assert.AreEqual(ResultType.Success, result.ResultType);
        var alice = await db.UniqueEmailEntities.FirstAsync(p => p.Id == idA, _token);
        var bob = await db.UniqueEmailEntities.FirstAsync(p => p.Id == idB, _token);
        Assert.AreEqual("Alice", alice.Name);
        Assert.AreEqual("Bobby", bob.Name);
    }

    [TestMethod]
    public async Task Patch_ChildCollectionWithNameResolver_WorksWithClrNameAndIgnoresPrimitiveArrays()
    {
        using var db = CreateHardeningDb();
        var services = BuildServices(o => o.UseNewtonsoftJsonPropertyNames());
        var service = new DataModelService<HardeningDbContext>(services, db);

        var parentId = Guid.NewGuid();
        var delta = new Delta<ParentWithJsonChildren> {
            [nameof(ParentWithJsonChildren.Id)] = parentId,
            [nameof(ParentWithJsonChildren.Name)] = "Parent",
            [nameof(ParentWithJsonChildren.Labels)] = Newtonsoft.Json.Linq.JArray.FromObject(new[] { "a", "b" }),
            [nameof(ParentWithJsonChildren.Children)] = Newtonsoft.Json.Linq.JArray.FromObject(new[] {
                new { Name = "Child1" }
            })
        };

        var result = await service.Patch(delta, _token);

        Assert.AreEqual(ResultType.Success, result.ResultType);
        Assert.AreEqual(2, result.Created);
        var child = await db.JsonChildItems.FirstOrDefaultAsync(p => p.ParentWithJsonChildrenId == parentId, _token);
        Assert.IsNotNull(child);
        Assert.AreEqual("Child1", child.Name);
    }

    [TestMethod]
    public async Task Patch_ChildEntity_PreservesModelContextLinkInPlugins()
    {
        using var db = CreateHardeningDb();
        ModelLink? capturedChildLink = null;
        var services = new ServiceCollection()
            .AddLogging()
            .AddModelPatch(o => o.UseNewtonsoftJsonPropertyNames())
            .AddScoped<IPrePatchPlugin>(_ => new LinkCapturingPlugin(link => capturedChildLink = link))
            .BuildServiceProvider();
        var service = new DataModelService<HardeningDbContext>(services, db);

        var parent = new ParentWithJsonChildren {
            Id = Guid.NewGuid(),
            Name = "Parent",
            Children = [new JsonChildItem { Name = "Child1" }]
        };

        var result = await service.Patch(parent.ToDelta(), _token);

        Assert.AreEqual(ResultType.Success, result.ResultType);
        Assert.IsNotNull(capturedChildLink);
        Assert.AreEqual(nameof(JsonChildItem.ParentWithJsonChildrenId), capturedChildLink.ChildProperty);
    }

    [TestMethod]
    public async Task Patch_CustomIntKeyGenerator_AutoGeneratesNonGuidPrimaryKey()
    {
        using var db = CreateHardeningDb();
        var services = BuildServices(o => o.AddKeyGenerator(new SequentialIntKeyGenerator()));
        var service = new DataModelService<HardeningDbContext>(services, db);

        var result = await service.Patch(new Delta<IntKeyParent> {
            [nameof(IntKeyParent.Name)] = "Generated"
        }, _token);

        Assert.AreEqual(ResultType.Success, result.ResultType);
        var created = result.Get<IntKeyParent>().FirstOrDefault();
        Assert.IsNotNull(created);
        Assert.IsGreaterThan(0, created.Id);
    }

    [TestMethod]
    public async Task Patch_CompositeKeyChild_InjectsParentForeignKeyWhenFkIsPrimaryKey()
    {
        using var db = CreateHardeningDb();
        var services = BuildServices();
        var service = new DataModelService<HardeningDbContext>(services, db);

        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var parent = new CompositeParent {
            Id = parentId,
            Name = "Parent",
            Children = [new CompositeChild { ChildId = childId, Value = "Hello" }]
        };

        var result = await service.Patch(parent.ToDelta(), _token);

        Assert.AreEqual(ResultType.Success, result.ResultType);
        var saved = await db.CompositeChildren.FirstOrDefaultAsync(p => p.ChildId == childId, _token);
        Assert.IsNotNull(saved);
        Assert.AreEqual(parentId, saved.CompositeParentId);
    }

    #endregion

    #region Test Helpers & Models

    private static IServiceProvider BuildServices(Action<ModelOptions>? configure = null)
    {
        return new ServiceCollection()
            .AddLogging()
            .AddModelPatch(configure)
            .BuildServiceProvider();
    }

    private static HardeningDbContext CreateHardeningDb()
    {
        var options = new DbContextOptionsBuilder<HardeningDbContext>()
            .UseInMemoryDatabase($"HardeningDb-{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new HardeningDbContext(options);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class HardeningDbContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<IntKeyParent> IntParents { get; set; }
        public DbSet<IntKeyChild> IntChildren { get; set; }
        public DbSet<JsonKeyEntity> JsonEntities { get; set; }
        public DbSet<NullableKeyEntity> NullableKeyEntities { get; set; }
        public DbSet<RestrictedEntity> RestrictedEntities { get; set; }
        public DbSet<UniqueEmailEntity> UniqueEmailEntities { get; set; }
        public DbSet<ParentWithJsonChildren> ParentsWithJsonChildren { get; set; }
        public DbSet<JsonChildItem> JsonChildItems { get; set; }
        public DbSet<CompositeParent> CompositeParents { get; set; }
        public DbSet<CompositeChild> CompositeChildren { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CompositeChild>()
                .HasKey(p => new { p.CompositeParentId, p.ChildId });
        }
    }

    private sealed class ConventionKeyEntity
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    private sealed class KeylessEntity
    {
        public string Description { get; set; } = string.Empty;
    }

    private sealed class NullableKeyEntity
    {
        [Key]
        public Guid? Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    private sealed class CircularParent
    {
        [Key]
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public CircularChild? Child { get; set; }
    }

    private sealed class CircularChild
    {
        [Key]
        public Guid Id { get; set; }
        public CircularParent? Parent { get; set; }
    }

    private sealed class JsonKeyEntity
    {
        [Key]
        [JsonProperty("entity_id")]
        public Guid Id { get; set; }

        [JsonProperty("title_name")]
        public string Title { get; set; } = string.Empty;

        public string Secret { get; set; } = string.Empty;
    }

    private sealed class IntKeyParent
    {
        [Key]
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public List<IntKeyChild> Items { get; set; } = [];
    }

    private sealed class IntKeyChild
    {
        [Key]
        public int Id { get; set; }
        public int IntKeyParentId { get; set; }
        public string Label { get; set; } = string.Empty;
    }

    private sealed class RestrictedEntity
    {
        [Key]
        public Guid Id { get; set; }

        public string MutableField { get; set; } = string.Empty;

        [JsonProperty("silent_field")]
        [PatchRestrict(PatchRestrictionType.DenyUpdateSilently)]
        public string SilentField { get; set; } = string.Empty;

        [JsonProperty("blocked_field")]
        [PatchRestrict(PatchRestrictionType.DenyUpdateBadRequest)]
        public string BlockedField { get; set; } = string.Empty;
    }

    [TenantOwned]
    private sealed class JsonTenantEntity
    {
        [Key]
        public Guid Id { get; set; }

        [TenantKey]
        [JsonProperty("tenant_id")]
        public string TenantId { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;
    }

    private sealed class ConfiguredMultiTenantEntity
    {
        [Key]
        public Guid Id { get; set; }

        [TenantKey]
        public string TenantId { get; set; } = string.Empty;
    }

    private sealed class StubTenantProvider(object? tenantKey) : ITenantProvider
    {
        public ValueTask<object?> GetTenantKey() => ValueTask.FromResult(tenantKey);
    }

    private sealed class FailingCommitTransaction : IDbContextTransaction
    {
        public Guid TransactionId { get; } = Guid.NewGuid();
        public void Commit() => throw new InvalidOperationException("Commit failed");
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.FromException(new InvalidOperationException("Commit failed"));
        public void Rollback() { }
        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Index(nameof(Email), IsUnique = true)]
    private sealed class UniqueEmailEntity
    {
        [Key]
        public Guid Id { get; set; }
        public string? Email { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    private sealed class ParentWithJsonChildren
    {
        [Key]
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public List<string> Labels { get; set; } = [];
        [JsonProperty("child_items")]
        public List<JsonChildItem> Children { get; set; } = [];
    }

    private sealed class JsonChildItem
    {
        [Key]
        public Guid Id { get; set; }
        public Guid ParentWithJsonChildrenId { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    private sealed class CompositeParent
    {
        [Key]
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public List<CompositeChild> Children { get; set; } = [];
    }

    private sealed class CompositeChild
    {
        [Key]
        public Guid CompositeParentId { get; set; }
        [Key]
        public Guid ChildId { get; set; }
        public string Value { get; set; } = string.Empty;
    }

    private sealed class LinkCapturingPlugin(Action<ModelLink?> onChild) : IPrePatchPlugin
    {
        public ValueTask<CoreOne.Results.IResult> Execute(ModelProcessContext context, CancellationToken cancellationToken = default)
        {
            if (context.Type == typeof(JsonChildItem))
                onChild(context.Context.Link);
            return ValueTask.FromResult(Result.Ok);
        }
    }

    private sealed class SequentialIntKeyGenerator : IKeyGenerator<int>
    {
        private int _next = 100;
        public int Create() => Interlocked.Increment(ref _next);
        public KeyModel CreateKey() => KeyModel.Create(Create());
    }

    #endregion
}
