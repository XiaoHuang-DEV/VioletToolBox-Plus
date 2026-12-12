import EdlFlashPage from "./EdlFlash";
import { useI18n } from "../i18n";

export default function GenericEdl() {
  const { t } = useI18n();
  return (
    <EdlFlashPage
      title={t("genericEdl.title")}
      subtitle={t("genericEdl.subtitle")}
      variant="generic"
    />
  );
}
