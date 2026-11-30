import { useQuery } from "@tanstack/react-query";
import { readBatchJob } from "@/api/certificate-batches";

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
