## Identify performers in an uploaded image

External tools can now ask Cove for likely performers in a still image without importing it. Existing library scans need no changes.

To use `POST /api/faces/identify`, enable AI Core and a version of AI Faces that implements `IFaceIdentificationProvider`. The configured Media AI Model Server must support `POST /v4/analyze/images/upload`. Cove returns 503 when identification is unavailable.

Anyone with both `faces.read` and `performers.read` can submit an image for matching against visible performers. Review who has both permissions. AI Faces sends a metadata-stripped JPEG to the configured model server. Restrict access to that server and protect the connection because the upload route accepts unauthenticated requests.

Follow the example in [Face identification](../../docs/face-identification.md). Verify that a portrait returns a face box and that a picture without faces returns an empty list. Neither request should create a library record.
