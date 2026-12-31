import { describe, expect, it } from "vitest";
import { getApiValidationFailureDetail, getRequestFailureDetail } from "../utils/requestFailure";

describe("API validation failure details", () => {
  it("distinguishes an unavailable visual encoder from an empty search", () => {
    const error = new Error('API Error 422: {"code":"visual_encoder_unavailable"}');
    expect(getRequestFailureDetail(error, "available")).toContain("AI model server");
  });

  it("shows the first ASP.NET validation problem detail", () => {
    const error = new Error(
      `API Error 400: ${JSON.stringify({
        title: "One or more validation errors occurred.",
        errors: { Password: ["Password must be 8-200 characters."] },
      })}`,
    );

    expect(getApiValidationFailureDetail(error)).toBe("Password must be 8-200 characters.");
  });

  it("shows safe conflict recovery instructions from the migration API", () => {
    const message = "Cove 1.3.0 cannot upgrade this database. Run Cove 1.2.x cleanup first.";
    const error = new Error(
      `API Error 409: ${JSON.stringify({
        code: "NAME_RULE_CONFLICTS",
        message,
        unresolvedGroupCount: 2,
        unresolvedClaimCount: 4,
      })}`,
    );

    expect(getApiValidationFailureDetail(error)).toBe(message);
  });

  it("tells a request timeout from a query the database stopped", () => {
    const message = "The database took too long to complete this request, so it was stopped.";
    const stopped = new Error(`API Error 504: ${JSON.stringify({ code: "QUERY_TIMEOUT", message })}`);
    const timedOut = new DOMException("API request timed out after 15000 ms.", "TimeoutError");

    expect(getRequestFailureDetail(stopped, "available")).toBe(message);
    expect(getRequestFailureDetail(timedOut, "available")).toContain("Settings → Server → Host & Network");
    // Something behind the server timed out, which the setting does not change.
    expect(getRequestFailureDetail(new Error("API Error 503: The provider timed out."), "available")).toBe(
      "The request timed out. Please try again.",
    );
  });

  it("shows safe conflict recovery instructions for mutation failures", () => {
    const message =
      "This tag can’t be deleted because it is still referenced by:\n• Library Helper\n• Segment Studio\nRemove or retag the related records in the listed extensions, then try again.";
    const error = new Error(
      `API Error 409: ${JSON.stringify({
        code: "TAG_DELETE_EXTENSION_REFERENCES",
        message,
        extensions: [
          { id: "com.example.library-helper", name: "Library Helper" },
          { id: "com.example.segment-studio", name: "Segment Studio" },
        ],
      })}`,
    );

    expect(getRequestFailureDetail(error, "available")).toBe(message);
  });
});
