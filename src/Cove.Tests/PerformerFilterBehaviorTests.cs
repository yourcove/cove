using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

[RequiresPostgres]
public class PerformerFilterBehaviorTests
{
    [Theory]
    [InlineData(CriterionModifier.Includes)]
    [InlineData(CriterionModifier.Excludes)]
    public async Task CountryCriterion_ListMatchesWholeNormalizedCountries(CriterionModifier modifier)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        context.Performers.AddRange(
            new Performer { Name = "Canadian", Country = "CA" },
            new Performer { Name = "American", Country = "US" },
            new Performer { Name = "Custom", Country = "Moon Colony" },
            new Performer { Name = "Partial", Country = "Canada West" },
            new Performer { Name = "Other", Country = "GB" },
            new Performer { Name = "Unknown" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var filter = new PerformerFilter
        {
            CountryCriterion = new CountryCriterion
            {
                Values = [" Canada ", "us", "moon colony", "CA", " "],
                Modifier = modifier,
            },
        };
        // Exercise the persisted/API shape as well as repository matching.
        filter = System.Text.Json.JsonSerializer.Deserialize<PerformerFilter>(
            System.Text.Json.JsonSerializer.Serialize(filter))!;
        var (items, totalCount) = await new PerformerRepository(context).FindAsync(
            filter, new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);

        Assert.Equal(3, totalCount);
        Assert.Equal(modifier == CriterionModifier.Includes
            ? ["American", "Canadian", "Custom"]
            : new[] { "Other", "Partial", "Unknown" }, items.Select(item => item.Name).Order().ToArray());
    }

    [Fact]
    public async Task CountryCriterion_ListFromApiJsonKeepsValues()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        context.Performers.AddRange(
            new Performer { Name = "Canadian", Country = "CA" },
            new Performer { Name = "American", Country = "US" },
            new Performer { Name = "Other", Country = "GB" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase) },
        };
        const string criterion = """{"value":"","values":["CA","US"],"modifier":"INCLUDES"}""";

        // The filter reaches the repository through JSON, so the list has to survive binding by the declared property type.
        var filter = System.Text.Json.JsonSerializer.Deserialize<PerformerFilter>(
            """{"countryCriterion":""" + criterion + "}", options)!;
        var related = System.Text.Json.JsonSerializer.Deserialize<VideoFilter>(
            """{"performerFilterCriterion":{"objectFilter":{"countryCriterion":""" + criterion + "}}}", options)!;
        var (items, totalCount) = await new PerformerRepository(context).FindAsync(
            filter, new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);

        Assert.Equal(["CA", "US"], related.PerformerFilterCriterion?.ObjectFilter?.CountryCriterion?.Values);
        Assert.Contains("\"values\":[\"CA\",\"US\"]", System.Text.Json.JsonSerializer.Serialize(filter, options));
        Assert.Equal(2, totalCount);
        Assert.Equal(["American", "Canadian"], items.Select(item => item.Name).Order().ToArray());
    }

    [Theory]
    [InlineData(CriterionModifier.Includes)]
    [InlineData(CriterionModifier.Excludes)]
    public async Task CountryCriterion_EmptyListDoesNotFilter(CriterionModifier modifier)
    {
        await using var scope = await CreateContextAsync();
        scope.Context.Performers.Add(new Performer { Name = "Unknown" });
        await scope.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var (_, totalCount) = await new PerformerRepository(scope.Context).FindAsync(
            new PerformerFilter { CountryCriterion = new CountryCriterion { Values = [], Modifier = modifier } },
            new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);
        Assert.Equal(1, totalCount);
    }

    [Theory]
    [InlineData(CriterionModifier.Equals, "Canada", "Canadian")]
    [InlineData(CriterionModifier.NotEquals, "Canada", "American")]
    [InlineData(CriterionModifier.Includes, "Canada", "Canadian")]
    [InlineData(CriterionModifier.Excludes, "Canada", "American")]
    public async Task CountryCriterion_NormalizesKnownNamesForSavedFilters(CriterionModifier modifier, string value, string expectedName)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        context.Performers.AddRange(
            new Performer { Name = "Canadian", Country = "CA" },
            new Performer { Name = "American", Country = "US" });
        if (modifier == CriterionModifier.Includes)
            context.Performers.AddRange(
                new Performer { Name = "Custom", Country = "Canada West" },
                new Performer { Name = "Unrelated", Country = "Catalonia" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            CountryCriterion = new CountryCriterion { Value = value, Modifier = modifier },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);

        if (modifier == CriterionModifier.Includes)
        {
            Assert.Equal(2, totalCount);
            Assert.Equal(["Canadian", "Custom"], items.Select(item => item.Name).Order().ToArray());
        }
        else
        {
            Assert.Equal(1, totalCount);
            Assert.Equal(expectedName, Assert.Single(items).Name);
        }
    }

    [Fact]
    public async Task StudiosCriterion_IncludesAll_RequiresVideosFromAllSelectedStudios()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var alphaStudio = new Studio { Name = "Alpha" };
        var betaStudio = new Studio { Name = "Beta" };

        context.Studios.AddRange(alphaStudio, betaStudio);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        await SeedPerformerAsync(context, "both-studios", alphaStudio, betaStudio);
        await SeedPerformerAsync(context, "alpha-only", alphaStudio);
        await SeedPerformerAsync(context, "beta-only", betaStudio);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            StudiosCriterion = new MultiIdCriterion
            {
                Value = [alphaStudio.Id, betaStudio.Id],
                Modifier = CriterionModifier.IncludesAll,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["both-studios"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task StudiosCriterion_ExcludedIds_RemovePerformersWithExcludedStudios()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var alphaStudio = new Studio { Name = "Alpha" };
        var betaStudio = new Studio { Name = "Beta" };

        context.Studios.AddRange(alphaStudio, betaStudio);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        await SeedPerformerAsync(context, "alpha-only", alphaStudio);
        await SeedPerformerAsync(context, "alpha-and-beta", alphaStudio, betaStudio);
        await SeedPerformerAsync(context, "beta-only", betaStudio);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            StudiosCriterion = new MultiIdCriterion
            {
                Value = [alphaStudio.Id],
                Excludes = [betaStudio.Id],
                Modifier = CriterionModifier.Includes,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["alpha-only"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task StudiosCriterion_DepthIncludesChildStudios()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var parentStudio = new Studio { Name = "Parent" };
        var childStudio = new Studio { Name = "Child", Parent = parentStudio };
        var otherStudio = new Studio { Name = "Other" };

        context.Studios.AddRange(parentStudio, childStudio, otherStudio);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        await SeedPerformerAsync(context, "child-performer", childStudio);
        await SeedPerformerAsync(context, "other-performer", otherStudio);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            StudiosCriterion = new MultiIdCriterion
            {
                Value = [parentStudio.Id],
                Modifier = CriterionModifier.Includes,
                Depth = -1,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["child-performer"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task StudiosCriterion_IncludesAll_WithHierarchy_RequiresMatchPerSelectedStudioGroup()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var parentA = new Studio { Name = "Parent A" };
        var childA = new Studio { Name = "Child A", Parent = parentA };
        var parentB = new Studio { Name = "Parent B" };
        var childB = new Studio { Name = "Child B", Parent = parentB };

        context.Studios.AddRange(parentA, childA, parentB, childB);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        await SeedPerformerAsync(context, "both-groups", childA, childB);
        await SeedPerformerAsync(context, "only-first-group", childA);
        await SeedPerformerAsync(context, "only-second-group", childB);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            StudiosCriterion = new MultiIdCriterion
            {
                Value = [parentA.Id, parentB.Id],
                Modifier = CriterionModifier.IncludesAll,
                Depth = -1,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["both-groups"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task NameCriterion_FiltersByPerformerName()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        context.Performers.AddRange(
            new Performer { Name = "Alice Example" },
            new Performer { Name = "Beth Example" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            NameCriterion = new StringCriterion
            {
                Value = "alice",
                Modifier = CriterionModifier.Includes,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["Alice Example"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task VideoCountCriterion_IsNullAndNotNull_UsePresenceSemantics()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var alphaStudio = new Studio { Name = "Alpha" };
        context.Studios.Add(alphaStudio);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        context.Performers.Add(new Performer { Name = "No Videos" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        await SeedPerformerAsync(context, "Has Video", alphaStudio);

        var repository = new PerformerRepository(context);

        var (nullItems, nullCount) = await repository.FindAsync(new PerformerFilter { VideoCountCriterion = new IntCriterion { Modifier = CriterionModifier.IsNull } }, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);
        var (notNullItems, notNullCount) = await repository.FindAsync(new PerformerFilter { VideoCountCriterion = new IntCriterion { Modifier = CriterionModifier.NotNull } }, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, nullCount);
        Assert.Equal(["No Videos"], nullItems.Select(performer => performer.Name ?? string.Empty).ToArray());
        Assert.Equal(1, notNullCount);
        Assert.Equal(["Has Video"], notNullItems.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task StudioCountCriterion_CountsDistinctStudios()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var alphaStudio = new Studio { Name = "Alpha" };
        var betaStudio = new Studio { Name = "Beta" };
        context.Studios.AddRange(alphaStudio, betaStudio);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        await SeedPerformerAsync(context, "one-studio", alphaStudio);
        await SeedPerformerAsync(context, "two-studios", alphaStudio, betaStudio, alphaStudio);
        await SeedPerformerWithVideoAsync(context, "no-studio", null);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            StudioCountCriterion = new IntCriterion
            {
                Value = 2,
                Modifier = CriterionModifier.Equals,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["two-studios"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task RemoteIdCriterion_WithProviderUsesProviderSpecificNullChecks()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        context.Performers.AddRange(
            new Performer
            {
                Name = "Has PMVStash",
                RemoteIds = [new PerformerRemoteId { Endpoint = "PMVStash", RemoteId = "pmv-1" }],
            },
            new Performer
            {
                Name = "Has StashDB",
                RemoteIds = [new PerformerRemoteId { Endpoint = "StashDB", RemoteId = "stash-1" }],
            },
            new Performer { Name = "No Remote" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);

        var (withProviderItems, withProviderCount) = await repository.FindAsync(new PerformerFilter
            {
                RemoteIdCriterion = new StringCriterion
                {
                    Value = "PMVStash",
                    Modifier = CriterionModifier.NotNull,
                },
            }, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        var (withoutProviderItems, withoutProviderCount) = await repository.FindAsync(new PerformerFilter
            {
                RemoteIdCriterion = new StringCriterion
                {
                    Value = "PMVStash",
                    Modifier = CriterionModifier.IsNull,
                },
            }, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, withProviderCount);
        Assert.Equal(["Has PMVStash"], withProviderItems.Select(performer => performer.Name ?? string.Empty).ToArray());
        Assert.Equal(2, withoutProviderCount);
        Assert.Equal(["Has StashDB", "No Remote"], withoutProviderItems.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task RemoteIdValueCriterion_FiltersByRemoteIdValue()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        context.Performers.AddRange(
            new Performer
            {
                Name = "Has PMV Value",
                RemoteIds = [new PerformerRemoteId { Endpoint = "PMVStash", RemoteId = "pmv-123" }],
            },
            new Performer
            {
                Name = "Has Different Value",
                RemoteIds = [new PerformerRemoteId { Endpoint = "PMVStash", RemoteId = "other-456" }],
            },
            new Performer { Name = "No Remote" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            RemoteIdValueCriterion = new StringCriterion
            {
                Value = "pmv-123",
                Modifier = CriterionModifier.Equals,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["Has PMV Value"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task CareerLengthCriterion_FiltersByComputedCareerYears()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        context.Performers.AddRange(
            new Performer
            {
                Name = "Long Career",
                CareerStart = new DateOnly(2010, 1, 1),
                CareerEnd = new DateOnly(2024, 1, 1),
            },
            new Performer
            {
                Name = "Short Career",
                CareerStart = new DateOnly(2021, 1, 1),
                CareerEnd = new DateOnly(2024, 1, 1),
            },
            new Performer { Name = "Unknown Career" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            CareerLengthCriterion = new IntCriterion
            {
                Value = 10,
                Modifier = CriterionModifier.GreaterThan,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["Long Career"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task AgeCriterion_UsesAgeAtDeathForDeceasedPerformers()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);

        context.Performers.AddRange(
            new Performer
            {
                Name = "Deceased Match",
                Birthdate = new DateOnly(1980, 6, 15),
                DeathDate = new DateOnly(2005, 6, 14),
            },
            new Performer
            {
                Name = "Living Match",
                Birthdate = today.AddYears(-24),
            },
            new Performer
            {
                Name = "Future Death Match",
                Birthdate = today.AddYears(-24),
                DeathDate = today.AddYears(5),
            });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);
        var filter = new PerformerFilter
        {
            AgeCriterion = new IntCriterion
            {
                Value = 24,
                Modifier = CriterionModifier.Equals,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 20, Sort = "name" }, TestContext.Current.CancellationToken);

        Assert.Equal(3, totalCount);
        Assert.Equal(["Deceased Match", "Future Death Match", "Living Match"], items.Select(performer => performer.Name ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task AgeCriterion_MatchesPossibleAgesForPartialDates()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        context.Performers.AddRange(
            new Performer
            {
                Name = "Partial Birth",
                Birthdate = new DateOnly(2000, 1, 1),
                BirthdatePrecision = DatePrecision.Year,
                DeathDate = new DateOnly(2026, 6, 15),
                DeathDatePrecision = DatePrecision.Day,
            },
            new Performer
            {
                Name = "Partial Death",
                Birthdate = new DateOnly(1994, 1, 1),
                BirthdatePrecision = DatePrecision.Year,
                DeathDate = new DateOnly(2017, 1, 1),
                DeathDatePrecision = DatePrecision.Year,
            });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);
        var age25 = await repository.FindAsync(
            new PerformerFilter { AgeCriterion = new IntCriterion { Value = 25, Modifier = CriterionModifier.Equals } },
            new FindFilter { Page = 1, PerPage = 20, Sort = "name" },
            TestContext.Current.CancellationToken);
        var age26 = await repository.FindAsync(
            new PerformerFilter { AgeCriterion = new IntCriterion { Value = 26, Modifier = CriterionModifier.Equals } },
            new FindFilter { Page = 1, PerPage = 20, Sort = "name" },
            TestContext.Current.CancellationToken);
        var age22 = await repository.FindAsync(
            new PerformerFilter { AgeCriterion = new IntCriterion { Value = 22, Modifier = CriterionModifier.Equals } },
            new FindFilter { Page = 1, PerPage = 20, Sort = "name" },
            TestContext.Current.CancellationToken);
        var age23 = await repository.FindAsync(
            new PerformerFilter { AgeCriterion = new IntCriterion { Value = 23, Modifier = CriterionModifier.Equals } },
            new FindFilter { Page = 1, PerPage = 20, Sort = "name" },
            TestContext.Current.CancellationToken);
        var notAge25 = await repository.FindAsync(
            new PerformerFilter { AgeCriterion = new IntCriterion { Value = 25, Modifier = CriterionModifier.NotEquals } },
            new FindFilter { Page = 1, PerPage = 20, Sort = "name" },
            TestContext.Current.CancellationToken);
        var notBetween25 = await repository.FindAsync(
            new PerformerFilter { AgeCriterion = new IntCriterion { Value = 25, Value2 = 25, Modifier = CriterionModifier.NotBetween } },
            new FindFilter { Page = 1, PerPage = 20, Sort = "name" },
            TestContext.Current.CancellationToken);

        Assert.Equal(["Partial Birth"], age25.Items.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Partial Birth"], age26.Items.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Partial Death"], age22.Items.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Partial Death"], age23.Items.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Partial Death"], notAge25.Items.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Partial Death"], notBetween25.Items.Select(performer => performer.Name).ToArray());
    }

    private static async Task SeedPerformerAsync(CoveContext context, string name, params Studio[] studios)
    {
        var performer = new Performer { Name = name };
        context.Performers.Add(performer);
        await context.SaveChangesAsync();

        foreach (var studio in studios)
        {
            var video = new Video
            {
                Title = $"{name}-{studio.Name}",
                StudioId = studio.Id,
            };

            context.Videos.Add(video);
            await context.SaveChangesAsync();

            context.Set<VideoPerformer>().Add(new VideoPerformer
            {
                VideoId = video.Id,
                PerformerId = performer.Id,
            });
            await context.SaveChangesAsync();
        }
    }

    [Theory]
    [InlineData(true, new[] { "Override", "Stored", "StoredAndOverride" })]
    [InlineData(false, new[] { "EmptyIds", "None" })]
    public async Task HasImageCriterion_MatchesStoredImageOrOverride(bool hasImage, string[] expected)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        SeedImagePerformers(context);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Round-trip through JSON, the shape saved filters and the API send.
        var filter = System.Text.Json.JsonSerializer.Deserialize<PerformerFilter>(
            System.Text.Json.JsonSerializer.Serialize(new PerformerFilter { HasImageCriterion = new BoolCriterion { Value = hasImage } }))!;
        var (items, totalCount) = await new PerformerRepository(context).FindAsync(
            filter, new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);

        Assert.Equal(expected.Length, totalCount);
        Assert.Equal(expected, items.Select(item => item.Name).Order().ToArray());
    }

    [Fact]
    public async Task HasImageCriterion_ComposesWithOtherCriteria()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        SeedImagePerformers(context);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var repository = new PerformerRepository(context);
        var page = new FindFilter { Page = 1, PerPage = 20 };

        var (anded, _) = await repository.FindAsync(new PerformerFilter
        {
            HasImageCriterion = new BoolCriterion { Value = true },
            NameCriterion = new StringCriterion { Value = "Stored", Modifier = CriterionModifier.Includes },
        }, page, TestContext.Current.CancellationToken);
        Assert.Equal(["Stored", "StoredAndOverride"], anded.Select(item => item.Name).Order().ToArray());

        // As a leaf of a filter expression: no image, or named "Override".
        var (ored, _) = await repository.FindAsync(null, page, TestContext.Current.CancellationToken, new FilterExpression<PerformerFilter>
        {
            Operator = FilterExpressionOperator.Or,
            Children =
            [
                new() { Filter = new PerformerFilter { HasImageCriterion = new BoolCriterion { Value = false } } },
                new() { Filter = new PerformerFilter { NameCriterion = new StringCriterion { Value = "Override", Modifier = CriterionModifier.Equals } } },
            ],
        });
        Assert.Equal(["EmptyIds", "None", "Override"], ored.Select(item => item.Name).Order().ToArray());
    }

    [Fact]
    public async Task HasImageCriterion_WorksAsRelatedPerformerCondition()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        await SeedPerformerWithVideoAsync(context, "Pictured", studio: null);
        await SeedPerformerWithVideoAsync(context, "Blank", studio: null);
        var pictured = await context.Performers.SingleAsync(p => p.Name == "Pictured", TestContext.Current.CancellationToken);
        pictured.ImageBlobId = "blob-pictured";
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var (items, _) = await new VideoRepository(context).FindAsync(new VideoFilter
        {
            PerformerFilterCriterion = new RelatedFilterCriterion<PerformerFilter>
            {
                ObjectFilter = new PerformerFilter { HasImageCriterion = new BoolCriterion { Value = false } },
            },
        }, new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);

        Assert.Equal(["Blank-video"], items.Select(item => item.Title).ToArray());
    }

    private static void SeedImagePerformers(CoveContext context)
        => context.Performers.AddRange(
            new Performer { Name = "Stored", ImageBlobId = "blob-stored" },
            new Performer { Name = "Override", ImageOverrideBlobId = "blob-override" },
            new Performer { Name = "StoredAndOverride", ImageBlobId = "blob-both", ImageOverrideBlobId = "blob-both-override" },
            new Performer { Name = "EmptyIds", ImageBlobId = "", ImageOverrideBlobId = "" },
            new Performer { Name = "None" });

    private static async Task SeedPerformerWithVideoAsync(CoveContext context, string name, Studio? studio)
    {
        var performer = new Performer { Name = name };
        context.Performers.Add(performer);
        await context.SaveChangesAsync();

        var video = new Video
        {
            Title = $"{name}-video",
            StudioId = studio?.Id,
        };

        context.Videos.Add(video);
        await context.SaveChangesAsync();

        context.Set<VideoPerformer>().Add(new VideoPerformer
        {
            VideoId = video.Id,
            PerformerId = performer.Id,
        });
        await context.SaveChangesAsync();
    }

    private static async Task<TestContextScope> CreateContextAsync()
    {
        var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        return new TestContextScope(database.CreateContext(), database);
    }

    private sealed class TestContextScope(CoveContext context, CovePostgresDatabase database) : IAsyncDisposable
    {
        public CoveContext Context { get; } = context;

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await database.DisposeAsync();
        }
    }
}
