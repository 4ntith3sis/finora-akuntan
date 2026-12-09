export type ApiEnvelope<T> = {
  success: boolean;
  message: string;
  data: T | null;
  errors: unknown | null;
};

export type HealthStatus = { status: "healthy" };
export type SystemInfo = {
  name: string;
  version: string;
  environment: string;
  runtime: string;
};
