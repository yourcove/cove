using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Cove.Data.Services;

/// <summary>
/// Stores the main file of each new video in the transaction that adds the video. The video and its file
/// point at each other, so the insert cannot hold both keys. <see cref="CoveContext"/> does not open a
/// transaction of its own around both writes, because <see cref="BlobReferenceSaveChangesInterceptor"/>
/// rejects a changed blob there, and because EF accepts the changes before such a transaction commits, so
/// a retry would lose them.
/// </summary>
internal sealed class InitialPrimaryFileInterceptor : DbTransactionInterceptor
{
    public static InitialPrimaryFileInterceptor Instance { get; } = new();

    public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        (eventData.Context as CoveContext)?.StoreInitialPrimaryFiles();
        return result;
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is CoveContext context)
            await context.StoreInitialPrimaryFilesAsync(cancellationToken);
        return result;
    }
}
