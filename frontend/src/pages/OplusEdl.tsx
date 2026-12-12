import EdlFlashPage from "./EdlFlash";
import { useI18n } from "../i18n";

export default function OplusEdl() {
  const { t } = useI18n();
  return (
    <EdlFlashPage
      title={t("oplusEdl.title")}
      subtitle={t("oplusEdl.subtitle")}
    />
  );
}
