# Exact ranking for Visual video search

Use **Videos → Visual** with an extension that requests `EmbeddingSearchOptions.RankOnly`.
The query must include both whole-video and section observations. The partial
asset index only covers section zero. Using it alone would exclude scenes from
the results. The number of observations to return, grouping, and the relevance
cutoff remain choices for the caller.

## Configure memory

1. Go to **Settings → Server → Host & Network**.
2. Set **Visual search RAM limit (MB)**. Press Enter or leave the field.
3. Run a Visual search or wait for the background refresh. Check the log for
   `Exact video search ready` on initial load.

The default is one quarter of the memory available to the runtime, up to 8 GiB.
The maximum is three quarters. The setting limits resident vector blocks. It
does not limit the whole process, temporary buffers or the OS file cache.
Each 100,000 additional 1,024-dimensional float32 vectors needs about 391 MiB
of coordinate storage. Blocks above the limit use a private temporary file
that closes when the cache is released. Disk reads can slow down searches.
Keep space available in the system temporary directory.

Set the limit to zero to release the cache and use PostgreSQL ranking only.
This leaves existing change tracking in place for any other running instances.
Changing the limit does not require video analysis or a restart.

## How ranking works

With AI Visual loaded, the background worker waits for the database schema
and loads eligible video vectors. The first load installs a revision table and
two triggers on `public.embeddings`. These record changes in the transaction
that wrote them. The worker refreshes approximately every 30 seconds. Each
cache query checks committed changes again in a repeatable-read transaction.
It reloads changed videos and rebuilds after truncation or a table replacement.

For unrestricted searches of AI Visual's 1,024-dimensional semantic vectors,
the CPU compares each eligible vector at full precision. PostgreSQL computes
the final cosine distances for the leading candidates and a band of near ties
in the same snapshot. The cache serializes scans and updates. Bandwidth, disk
I/O and concurrent searches affect latency.

Restricted readers, small ID sets, other dimensions and incompatible requests
use the normal filtered database query. The same fallback applies when change
tracking or temporary storage fails. A query that only needs ranks receives
host type, host ID, section index and distance. Callers that need complete
embedding rows must leave `RankOnly` unset.
