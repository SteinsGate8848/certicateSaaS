import { useQuery } from "@tanstack/react-query";
import { listRows, readBatchJob, type QuoteSelection, type Selection } from "@/api/certificate-batches";

export function useBatchJob(scope: string, jobId: string | null) {
  return useQuery({
    queryKey: ["batch-job", scope, jobId], enabled: !!jobId,
    queryFn: ({ signal }) => readBatchJob(jobId!, signal),
    refetchInterval: (query) => {
      const job = query.state.data;
      if (!job || (job.status !== "queued" && job.status !== "running")) return false;
      return Math.max(250, job.pollAfterMs);
    },
  });
}

// E1 accepts all ready rows or explicit inclusions. Resolve exceptions against one validation across pages.
export async function quoteSelection(batchId: string, validationId: string, selection: Selection): Promise<QuoteSelection> {
  if (!selection.all) return { mode: "selected", rowIds: [...selection.ids].sort() };
  if (!selection.ids.length) return { mode: "allReady" };
  const excluded = new Set(selection.ids);
  const rowIds: string[] = [];
  for (let page = 1; ; page++) {
    const data = await listRows(batchId, validationId, "ready", page);
    rowIds.push(...data.items.filter((r) => !excluded.has(r.rowId)).map((r) => r.rowId));
    if (page >= data.totalPages) return { mode: "selected", rowIds: rowIds.sort() };
  }
}
