import { act, render, screen, fireEvent, renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

const mockSetRating = vi.fn();
const mockGet = vi.fn();

vi.mock("../api/client", () => ({
  entityEngagement: {
    get: (...args: unknown[]) => mockGet(...args),
    setRating: (...args: unknown[]) => mockSetRating(...args),
    setFavorite: vi.fn(),
  },
}));

import { AspectRatingsPanel } from "../components/AspectRatingsPanel";
import { useEntityEngagement } from "../hooks/useEntityEngagement";

describe("useEntityEngagement", () => {
  it("stores a rating saved for one image under that image after the viewer moved to another", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
    queryClient.setQueryData(["engagement", "image", 1], { hostId: 1, rating: null, likeCount: 0 });
    queryClient.setQueryData(["engagement", "image", 2], { hostId: 2, rating: 20, likeCount: 5 });
    let resolveSave!: (value: unknown) => void;
    mockSetRating.mockReturnValue(new Promise((resolve) => (resolveSave = resolve)));
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
    );
    const { result, rerender } = renderHook(({ id }) => useEntityEngagement("image", id), {
      wrapper,
      initialProps: { id: 1 },
    });

    act(() => result.current.setRating(80));
    await waitFor(() => expect(mockSetRating).toHaveBeenCalledWith("image", 1, { value: 80, aspect: "overall" }));

    // The viewer turns to the next image while the save is still in flight.
    rerender({ id: 2 });
    await act(async () => resolveSave({ hostId: 1, rating: 80, likeCount: 0 }));

    await waitFor(() => expect(queryClient.getQueryData(["engagement", "image", 1])).toMatchObject({ rating: 80 }));
    expect(queryClient.getQueryData(["engagement", "image", 2])).toMatchObject({ hostId: 2, rating: 20, likeCount: 5 });
    expect(result.current.rating).toBe(20);
  });

  it("advances from the requested rating while earlier steps save in order", async () => {
    const queryClient = new QueryClient();
    queryClient.setQueryData(["engagement", "video", 8], { hostId: 8, rating: 20 });
    let finish!: () => void;
    mockSetRating
      .mockReset()
      .mockImplementationOnce(
        () =>
          new Promise((resolve) => {
            finish = () => resolve({ hostId: 8, rating: 30 });
          }),
      )
      .mockResolvedValueOnce({ hostId: 8, rating: 40 });
    const { result } = renderHook(() => useEntityEngagement("video", 8, { enabled: false }), {
      wrapper: ({ children }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>,
    });
    act(() => result.current.setRating(30));
    await waitFor(() => expect(result.current.rating).toBe(30));
    act(() => result.current.setRating(40));
    await waitFor(() => expect(result.current.rating).toBe(40));
    expect(mockSetRating).toHaveBeenCalledOnce();
    await act(async () => finish());
    await waitFor(() => expect(result.current.ratingPending).toBe(false));
    expect(mockSetRating).toHaveBeenCalledTimes(2);
    expect(result.current.rating).toBe(40);
  });
  it("keeps the latest step for each aspect while saving another one", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
    client.setQueryData(["engagement", "video", 8, "ratings"], { hostId: 8, ratings: {} });
    let first!: () => void;
    mockSetRating
      .mockReset()
      .mockResolvedValue({ hostId: 8 })
      .mockImplementationOnce(
        () =>
          new Promise((resolve) => {
            first = () => resolve({ hostId: 8 });
          }),
      );
    render(
      <QueryClientProvider client={client}>
        <AspectRatingsPanel hostType="video" hostId={8} canRate />
      </QueryClientProvider>,
    );
    const audio = screen.getByRole("slider", { name: "Audio rating" });
    const quality = screen.getByRole("slider", { name: "Video Quality rating" });
    fireEvent.keyDown(audio, { key: "4" });
    await waitFor(() => expect(audio).toHaveValue("4"));
    fireEvent.keyDown(quality, { key: "3" });
    await waitFor(() => expect(quality).toHaveValue("3"));
    fireEvent.keyDown(audio, { key: "ArrowRight" });
    await act(async () => first());
    await waitFor(() => expect(mockSetRating).toHaveBeenLastCalledWith("video", 8, { aspect: "audio", value: 100 }));
    expect(audio).toHaveValue("5");
    expect(quality).toHaveValue("3");
  });
  it("reports the engagement loaded only after it was read on this mount, not from an older cached copy", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 0 } } });
    queryClient.setQueryData(["engagement", "video", 1], { hostId: 1, resumeTime: 0 });
    let resolveGet!: (value: unknown) => void;
    mockGet.mockReturnValue(new Promise((resolve) => (resolveGet = resolve)));
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
    );
    const { result } = renderHook(() => useEntityEngagement("video", 1), { wrapper });

    expect(result.current.engagement).toMatchObject({ resumeTime: 0 });
    expect(result.current.engagementLoaded).toBe(false);

    await act(async () => resolveGet({ hostId: 1, resumeTime: 300 }));

    await waitFor(() => expect(result.current.engagementLoaded).toBe(true));
    expect(result.current.engagement).toMatchObject({ resumeTime: 300 });
  });
});
