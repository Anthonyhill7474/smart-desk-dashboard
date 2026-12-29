type MessageProps = { message: string };

export function LoadingState({ message }: MessageProps) {
  return <p role="status">{message}</p>;
}

export function EmptyState({ message }: MessageProps) {
  return <p role="status">{message}</p>;
}

export function ErrorState({ message, onRetry }: MessageProps & { onRetry?: () => void }) {
  return (
    <>
      <p role="status">{message}</p>
      {onRetry && <button type="button" onClick={onRetry}>Retry</button>}
    </>
  );
}
