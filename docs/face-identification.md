# Identify performers in an uploaded image

`POST /api/faces/identify` accepts one multipart image. It searches local faces linked to performers visible to the caller. Cove does not import the upload, create face records, or train on the result.

## Setup

Enable AI Core and a version of AI Faces that implements `IFaceIdentificationProvider`. Configure AI Core with the AI server and the same face detector and embedder used for the library. Matching uses the existing 512-dimensional face snapshots. A library with no linked snapshots will return empty candidate lists.

Use a Media AI Model Server version that supports `POST /v4/analyze/images/upload`. AI Faces sends an upright, metadata-stripped JPEG directly to the configured AI server over HTTP. Identification needs no shared directory or path mapping. Existing library scans still use their configured paths.

The model server accepts unauthenticated requests. Restrict its network access to trusted clients and use a protected connection between Cove and the model server. External tools should call Cove with their scoped token.

Use a token with `faces.read` and `performers.read`. Send the file itself over HTTPS.

```sh
curl --fail-with-body "$COVE_URL/api/faces/identify" \
  -H "Authorization: Bearer $COVE_TOKEN" \
  -F image=@photo.jpg -F maxResults=3 -F includeAnnotatedImage=true
```

| Form field | Meaning |
| --- | --- |
| `image` | Required still JPEG, PNG or WebP. Maximum 10 MiB, 16 million pixels and 8192 pixels on either side. |
| `maxResults` | 1–10 distinct performers per face, default 5. |
| `minSimilarity` | Optional cosine similarity floor from 0 to 1. Defaults to the AI Faces identity match threshold. |
| `includeAnnotatedImage` | Set to `true` for a Base64 JPEG in `annotatedImage`. Defaults to `false`. |

## Reading the result

If the first pass detects no faces, Cove tries once more with a grey border to help with tightly cropped portraits. This costs one extra inference request. A detected face with no matching performer does not trigger a retry. Cove clips the boxes to the original image and omits the border from the annotated JPEG.

Cove returns the display width and height after applying EXIF orientation. Each bounding box starts at its top left, measured in pixels from the top left of that upright image. A response without the optional JPEG can look like this.

```json
{
  "width": 640, "height": 480, "faceCount": 1,
  "faces": [{
    "index": 0, "detectionConfidence": 0.98,
    "boundingBox": { "x": 180, "y": 45, "width": 120, "height": 135 },
    "matches": [
      { "performerId": 7, "performerName": "Example", "faceId": 12, "similarity": 0.83 }
    ]
  }]
}
```

Check for an empty `faces` array before reading the first face. Check each face for empty `matches` before using its top candidate. Both are successful responses. A detection can lack a usable embedding or a sufficiently similar visible performer. AI Faces searches a bounded set of nearest snapshots, so duplicate snapshots and inaccessible performers can reduce the number of matches. Candidates are sorted by descending similarity. The score measures cosine similarity and does not give a probability of identity.

Invalid requests return 400, oversized images return 413 and a busy server returns 429. If identification is unavailable (503), check the extension, AI Core connection, loaded face models and upload endpoint support. A provider timeout returns 504.
