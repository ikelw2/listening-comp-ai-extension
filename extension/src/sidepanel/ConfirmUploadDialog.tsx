import { useEffect, useRef } from 'react';

/** A single paragraph this long is probably text that still needs splitting. */
const LONG_SINGLE_PARAGRAPH = 300;

function formatDuration(ms: number): string {
  const s = Math.round(ms / 1000);
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}

/** Shows the passage split into paragraphs, as the API will receive it, before uploading. */
export function ConfirmUploadDialog({
  open,
  text,
  audioMs,
  onConfirm,
  onCancel,
}: {
  open: boolean;
  text: string;
  audioMs: number;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const ref = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    if (open && !dialog.open) dialog.showModal();
    if (!open && dialog.open) dialog.close();
  }, [open]);

  const paragraphs = text.split(/\n\s*\n/).map((p) => p.trim()).filter((p) => p !== '');

  return (
    <dialog
      ref={ref}
      className="confirm"
      onCancel={(e) => {
        e.preventDefault(); // Escape: let React state close it
        onCancel();
      }}
    >
      <h2>Upload this passage?</h2>
      <p>
        Confirm you wish to upload the passage as it appears below. Each numbered block is one paragraph; paragraphs
        come from blank lines in the text box.
      </p>
      <div className="meta">
        {paragraphs.length} {paragraphs.length === 1 ? 'paragraph' : 'paragraphs'} · audio {formatDuration(audioMs)}
      </div>

      {paragraphs.length === 0 && <p className="warning">There's no article text. Only the audio will be uploaded.</p>}
      {paragraphs.length === 1 && paragraphs[0].length > LONG_SINGLE_PARAGRAPH && (
        <p className="warning">
          This is all one paragraph. If it should be split, cancel and add blank lines between paragraphs.
        </p>
      )}

      {paragraphs.length > 0 && (
        <ol className="preview">
          {paragraphs.map((p, i) => (
            <li key={i}>{p}</li>
          ))}
        </ol>
      )}

      <div className="row">
        <button onClick={onConfirm} autoFocus>
          Upload
        </button>
        <button className="secondary" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </dialog>
  );
}
