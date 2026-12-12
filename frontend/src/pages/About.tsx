import { Button, Card, Chip } from "@heroui/react";
import { api } from "../lib/api";
import {
  Code2,
  Crown,
  Gift,
  Heart,
  Music2,
  Send,
  Tv,
  Package,
  Globe,
  UserRound,
} from "lucide-react";

// Contributors (carried over from the legacy AboutToolView roster, sorted by join date; one garbled name in the source could not be recovered and is omitted).
const CONTRIBUTORS = ["KuroNeko", "昔日", "皓皓的小月", "仁济", "王听", "月饼"];

// Core toolchain tags (legacy AboutToolView labels).
const TECH_TAGS = ["C#", ".NET 10", "WPF", "WebView2", "React 19", "HeroUI v3"];

// Acknowledged open-source projects (legacy AboutToolView labels, A-Z order).
const OPEN_SOURCE_TAGS = [
  "7-Zip",
  "aapt-arm-pie",
  "Android SDK Platform-Tools (ADB / Fastboot)",
  "AOSP avbtool / libavb",
  "AOSP lpmake",
  "aria2",
  "Bouncy Castle",
  "Google Protocol Buffers",
  "KernelPatch / kptools",
  "KernelSU",
  "Magisk (magiskboot)",
  "Newtonsoft.Json",
  "payload-dumper",
  "Scrcpy",
  "SharpCompress",
  "SharpEDL",
  "SharpVectors",
  "SukiSU Ultra",
  "ZstdSharp",
  "高通工具箱",
];

// Donors (legacy AboutToolView labels).
const DONORS = [
  "白纸",
  "波仔",
  "𝗛𝗬𝗣𝗘𝗥",
  "kh",
  "老板来十斤爱情回家喂猪",
  "林夕",
  "落魄鱼",
  "萌混果宫",
  "匿名网友子旋",
  "王小桃",
  "小洺",
  "云",
  "曜日",
  "月饼",
];

// Social links (legacy AboutToolView links; SocialMediaButton_Click opens them in the system browser).
const SOCIALS = [
  { name: "哔哩哔哩", url: "https://b23.tv/wk4Qp7a", icon: Tv },
  { name: "酷安", url: "https://www.coolapk.com/u/33872028", icon: Package },
  { name: "抖音", url: "https://v.douyin.com/QiMp0Hpcx9w/", icon: Music2 },
  { name: "GitHub", url: "https://github.com/Smart-Paocai", icon: Globe },
  { name: "Telegram", url: "https://t.me/violettoolbox", icon: Send },
];

const openSocial = async (url: string) => {
  try {
    await api.shellOpenExternal(url);
  } catch (e) {
    console.debug("[about] openExternal failed:", e);
  }
};

export default function About() {
  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">关于</h1>
          <p className="page-subtitle">紫罗兰工具箱 · 开发者与致谢</p>
        </div>
      </div>

      <div className="flex flex-col gap-3">
        {/* Project author */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <UserRound size={16} className="text-accent" /> 项目作者
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-row items-center gap-4">
            <div className="flex h-16 w-16 shrink-0 items-center justify-center rounded-full bg-accent/10 text-accent">
              <UserRound size={30} strokeWidth={1.6} />
            </div>
            <div className="min-w-0">
              <div className="flex flex-wrap items-center gap-2.5">
                <span className="text-[17px] font-semibold">泡菜</span>
                <Chip color="accent" variant="soft" size="sm">
                  前后端开发 &amp; 核心架构
                </Chip>
              </div>
              <p className="mt-1.5 text-[13px] leading-relaxed text-foreground/55">
                该项目由哔哩哔哩UP主"泡菜学不会"开发，开发此项目希望能为安卓玩机生态贡献自己的一份力量。
              </p>
            </div>
          </Card.Content>
        </Card>

        {/* Support the author and social links */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Gift size={16} className="text-accent" /> 支持开发者
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4 md:flex-row">
            <div className="md:w-[240px] md:shrink-0">
              <div className="grid grid-cols-2 gap-2">
                {[
                  { name: "支付宝", img: "zfb.png", sub: "支付宝 Alipay", cls: "text-[#0969DA]" },
                  { name: "微信", img: "wx.png", sub: "微信 Wechat", cls: "text-[#1A7F37]" },
                ].map((q) => (
                  <div
                    key={q.name}
                    className="flex flex-col items-center gap-1.5 rounded-xl p-1"
                  >
                    <img
                      src={q.img}
                      alt={`${q.name}收款码`}
                      className="aspect-square w-full rounded-lg object-contain"
                    />
                    <span className={`text-[11.5px] font-medium ${q.cls}`}>{q.sub}</span>
                  </div>
                ))}
              </div>
            </div>
            <div className="min-w-0 flex-1">
              <p className="text-[13px] leading-relaxed text-foreground/55">
                如果您觉得我们的作品还不错，您可以对本程序进行赞赏，1块2块不嫌少，您的支持是对本程序持续免费维护的最大动力，我们会在您的支持下优化得越来越好！
              </p>
              <div className="mt-3 text-[12.5px] font-medium text-foreground/60">社交媒体</div>
              <div className="mt-2 flex flex-wrap gap-2">
                {SOCIALS.map((s) => (
                  <Button
                    key={s.name}
                    variant="outline"
                    size="sm"
                    aria-label={`${s.name}：泡菜学不会`}
                    onPress={() => openSocial(s.url)}
                    className="inline-flex h-8 items-center gap-1.5 rounded-xl border border-foreground/10 bg-surface px-3 text-[12.5px] font-medium text-foreground/70 transition-colors hover:bg-foreground/5"
                  >
                    <s.icon size={14} />
                    {s.name}
                  </Button>
                ))}
              </div>
            </div>
          </Card.Content>
        </Card>

        {/* Special thanks */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Crown size={16} className="text-accent" /> 特别鸣谢以下成员对代码的贡献（按加入时间排序）
            </h2>
          </Card.Header>
          <Card.Content>
            <div className="flex flex-wrap gap-2">
              {CONTRIBUTORS.map((c) => (
                <Chip key={c} variant="soft" size="md">
                  {c}
                </Chip>
              ))}
              <Chip variant="soft" size="md" className="text-foreground/40">
                虚位以待...
              </Chip>
            </div>
          </Card.Content>
        </Card>

        {/* Toolchain and open-source acknowledgements */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Code2 size={16} className="text-accent" /> 技术栈与开源致谢
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            <div>
              <div className="mb-2 text-[13px] font-semibold">核心开发环境</div>
              <div className="flex flex-wrap gap-2">
                {TECH_TAGS.map((t) => (
                  <Chip key={t} variant="soft" size="sm">
                    {t}
                  </Chip>
                ))}
              </div>
            </div>
            <div className="my-1 h-px bg-foreground/10" />
            <div>
              <div className="mb-2 flex items-center gap-1.5 text-[13px] font-semibold">
                <Heart size={13} className="text-danger" /> 特别鸣谢开源项目（名称按A~Z排序）
              </div>
              <div className="flex flex-wrap gap-2">
                {OPEN_SOURCE_TAGS.map((t) => (
                  <Chip key={t} variant="soft" size="sm">
                    {t}
                  </Chip>
                ))}
              </div>
            </div>
          </Card.Content>
        </Card>

        {/* Sponsorship and support */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Gift size={16} className="text-accent" /> 赞助与支持
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <p className="text-[13px] text-foreground/55">
              感谢以下用户的慷慨捐赠，你们的支持是工具持续免费维护的动力！
            </p>
            <div className="flex flex-wrap gap-2">
              {DONORS.map((d) => (
                <Chip key={d} variant="soft" size="sm">
                  {d}
                </Chip>
              ))}
            </div>
            <p className="text-center text-[12px] text-foreground/40">
              以及众多未留名的爱心网友，致以最诚挚的感谢！
            </p>
          </Card.Content>
        </Card>
      </div>
    </div>
  );
}
