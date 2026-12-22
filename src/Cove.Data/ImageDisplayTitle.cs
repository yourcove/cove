using System.Reflection;
using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace Cove.Data;

/// <summary>
/// The name an image sorts under by title: its title or, for an untitled image, the file name in its first
/// path (<see cref="Image.MinPath"/>). Both columns are on the image row, so an expression index can serve
/// the sort; looking the name up in the files table cannot be indexed and reads every image for each page.
/// </summary>
public static class ImageDisplayTitle
{
    /// <summary>
    /// Everything before the file name. An image inside an archive keeps its folders within the archive in
    /// its file name, so its path is cut after the archive's virtual folder rather than at the last separator.
    /// </summary>
    // The IX_images_display_title indexes repeat this pattern: PostgreSQL uses them only for the identical
    // expression, so changing the pattern needs a migration that rebuilds both.
    internal const string FolderPattern = @"^(?:.*#virtual/|(?!.*#virtual/).*[/\\])";

    internal static readonly MethodInfo KeyMethod = typeof(ImageDisplayTitle).GetMethod(nameof(Key))!;

    public static string? Key(string? title, string? firstPath)
        => throw new InvalidOperationException("This method can only be evaluated by PostgreSQL.");

    internal static void Configure(ModelBuilder modelBuilder)
        => modelBuilder.HasDbFunction(KeyMethod).HasTranslation(arguments =>
        {
            var title = arguments[0];
            var mapping = title.TypeMapping;
            SqlExpression Text(string value) => new SqlConstantExpression(value, typeof(string), mapping);
            SqlExpression Function(string name, params SqlExpression[] operands)
                => new SqlFunctionExpression(name, operands, nullable: true, operands.Select(_ => false), typeof(string), mapping);

            var fileName = Function("regexp_replace", arguments[1], Text(FolderPattern), Text(string.Empty));
            return Function("COALESCE", Function("NULLIF", title, Text(string.Empty)), fileName);
        });
}
