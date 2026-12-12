import { useState } from "react";
import { AlertDialog, Button, Input } from "@heroui/react";
import { TriangleAlert } from "lucide-react";
import { useI18n } from "../i18n";

export interface ConfirmSpec {
  /** Dialog title */
  title: string;
  /** Warning description (detailed consequences) */
  description: string;
  /** Confirmation phrase the user must type manually; matches the backend confirm gate. The confirm button stays disabled until it matches. */
  confirmText: string;
  /** Confirm button label */
  confirmLabel?: string;
  /** Action run after confirmation */
  action: () => void;
}

interface Props {
  spec: ConfirmSpec | null;
  onClose: () => void;
}

/**
 * Shared confirmation dialog for destructive operations.
 * The user must type the confirmation phrase to enable the confirm button,
 * which prevents an accidental single-click; the phrase maps one-to-one to the
 * backend RequireConfirm gate (server-side second check).
 */
export default function ConfirmDialog({ spec, onClose }: Props) {
  const { t } = useI18n();
  const [text, setText] = useState("");
  const matched = !!spec && text.trim() === spec.confirmText;

  const close = () => {
    setText("");
    onClose();
  };

  const confirm = () => {
    if (!spec || !matched) return;
    const action = spec.action;
    close();
    action();
  };

  return (
    <AlertDialog.Root isOpen={!!spec} onOpenChange={(o) => (o ? undefined : close())}>
      <AlertDialog.Trigger />
      <AlertDialog.Backdrop>
        <AlertDialog.Container className="fixed inset-0 z-50">
          <AlertDialog.Dialog>
            <AlertDialog.Header>
              <AlertDialog.Icon status="danger">
                <TriangleAlert size={18} />
              </AlertDialog.Icon>
              <AlertDialog.Heading>{spec?.title ?? ""}</AlertDialog.Heading>
            </AlertDialog.Header>
            <AlertDialog.Body>
              <p className="whitespace-pre-wrap break-words text-[13px] leading-relaxed text-foreground/70">
                {spec?.description ?? ""}
              </p>
              <div className="mt-3">
                <div className="mb-1.5 text-[12.5px] font-medium text-danger">
                  {t("confirm.prompt", { phrase: spec?.confirmText ?? "" })}
                </div>
                <Input
                  value={text}
                  onChange={(e) => setText(e.target.value)}
                  placeholder={spec?.confirmText ?? ""}
                  aria-label={t("confirm.phraseLabel")}
                />
              </div>
            </AlertDialog.Body>
            <AlertDialog.Footer>
              <Button variant="secondary" onPress={close}>
                {t("common.cancel")}
              </Button>
              <Button variant="danger" onPress={confirm} isDisabled={!matched}>
                {spec?.confirmLabel ?? t("common.confirm")}
              </Button>
            </AlertDialog.Footer>
          </AlertDialog.Dialog>
        </AlertDialog.Container>
      </AlertDialog.Backdrop>
    </AlertDialog.Root>
  );
}
