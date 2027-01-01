**Ngôn ngữ / Languages:** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

[![Release](https://img.shields.io/github/v/release/XiaoHuang-DEV/VioletToolBox-Plus?label=Release)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases)
[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-blue.svg)](../LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20MacOS%2012%2B-2ea44f)
[![Stars](https://img.shields.io/github/stars/XiaoHuang-DEV/VioletToolBox-Plus?label=Stars)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/stargazers)

> [!WARNING]
> **Dự án hiện vẫn đang ở giai đoạn không ổn định, có thể gây ra rủi ro hỏng thiết bị; vui lòng tự tìm hiểu kỹ rủi ro trước khi sử dụng**
>
> Flash, sửa bảng phân vùng, ghi GPT / Super, ký lại AVB và thao tác EDL có thể khiến thiết bị không khởi động được, mất dữ liệu hoặc hỏng phần cứng; trước khi dùng hãy đọc giới hạn an toàn và [an toàn ghi thiết bị](DEVICE-SAFETY.md), đối chiếu đúng model, phiên bản firmware và khe chạy, đồng thời sao lưu dữ liệu quan trọng

## Tổng quan dự án

Bộ công cụ flash và sửa chữa thiết bị Android cho Windows 10/11 x64 và MacOS 12 trở lên (chip Apple), tích hợp Fastboot, ADB, TWRP, Qualcomm EDL 9008, giải nén OFP/OPS/Payload, sửa Super, cài module, chiếu màn hình và kết nối MCP; giao diện hỗ trợ chuyển giữa tiếng Trung giản thể, English và 日本語, lựa chọn ngôn ngữ được lưu trong cấu hình cục bộ

Phiên bản hiện tại: 4.2.0

## Nguồn gốc dự án

VioletToolBox-Plus là dự án phái sinh của [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox), tiếp tục phát triển dựa trên mã nguồn của tác giả gốc Smart-Paocai và các cộng tác viên, không phải dự án mới được lập độc lập; bản quyền thiết kế, triển khai và logic thao tác thiết bị của dự án thượng nguồn thuộc về tác giả và cộng tác viên gốc; dự án được phát hành theo GPL-3.0, chi tiết thay đổi xem [NOTICE](../NOTICE)

## Cải tiến chính so với dự án thượng nguồn

- Tích hợp dịch vụ MCP stdio, đóng gói thao tác thiết bị thành công cụ được kiểm soát cho Agent client tương thích MCP
- Windows dùng host WPF với WebView2, MacOS dùng host Avalonia với WKWebView; hai nền tảng dùng chung giao diện React và Bridge thống nhất, mang lại tương tác và phản hồi trạng thái nhất quán
- Hình thức phân phối đổi từ gói portable sang ứng dụng cài đặt Windows, có trình hướng dẫn cài đặt, lối tắt Start menu và desktop, cùng mục gỡ cài đặt
- Thêm cổng an toàn độc lập cho chuỗi flash: phân vùng quan trọng và chưa xác định bị từ chối mặc định, thao tác phá hủy được xác nhận kép ở giao diện và chương trình, trước khi ghi đọc lại bảng phân vùng và đối chiếu số serial

## Tổng quan tính năng

| Nhóm | Khả năng |
| --- | --- |
| Flash | Flash cơ bản, flash trực quan (không gian làm việc phân vùng ADB / Fastboot), flash OPLUS Fastboot, OPLUS EDL, EDL chung |
| Phân vùng và hệ thống | Đọc/ghi phân vùng Fastboot, flash và sao lưu TWRP, slot GPT, sao lưu và khôi phục phân vùng |
| Xử lý firmware | Giải nén OFP/OPS, giải nén Payload, gộp Super, vá ngoại tuyến |
| Quản lý thiết bị | Quản lý ứng dụng ADB, truyền tệp, chiếu màn hình và chụp ảnh, khu vực module, khu vực tải và sửa mạng, hạ cấp ColorOS |
| Tự động hóa | Dịch vụ MCP stdio tích hợp và Skill flash Agent, cho phép Agent bên ngoài gọi thao tác thiết bị |

### Flash trực quan

Đọc bảng phân vùng hiện tại của thiết bị qua ADB hoặc Fastboot, hỗ trợ đọc lại phân vùng, ghi hoặc xóa phân vùng đã chọn, xuất GPT và rawprogram XML; trước khi ghi, đọc lại bảng phân vùng và đối chiếu số serial để tránh ghi nhầm sang thiết bị khác

### Skill flash Agent

Kho mã nguồn có [Skill flash Agent](../skills/violet-toolbox-flash/SKILL.md) dành cho Agent client tương thích MCP, hướng dẫn kết nối, chọn đường flash, tham số công cụ, từ xác nhận, poll sự kiện tác vụ dài và giới hạn an toàn; trang Agent Access trên desktop cũng cung cấp Skill này để xem trước, sao chép hoặc xuất ZIP

## Tải về và cài đặt

Tải gói cài đặt Windows từ [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases), tên tệp có dạng `VioletToolBox-<phiên bản>-x64-Setup.exe`. Bản MacOS được build trên máy MacOS chip Apple bằng `scripts/macos/package-macos.sh`, tạo ra `VioletToolBox.app` và `VioletToolBox-<phiên bản>-arm64.dmg`. Khi trang phát hành cung cấp `SHA256SUMS.txt` cho gói tương ứng, kiểm tra bằng `certutil -hashfile` hoặc `sha256sum`

### Môi trường chạy

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- Driver Qualcomm 9008 tự chuẩn bị theo dòng máy
- Công cụ độc quyền Qualcomm: đặt `fh_loader.exe`, `QSaharaServer.exe` vào `Tools\` trong thư mục cài đặt cho chức năng EDL; đặt `Neko.exe`, `NDM.exe` vào `exe\` cho khu vực tải; gói cài đặt không kèm các công cụ này và giao diện sẽ báo cài đặt có thể chưa hoàn chỉnh khi thiếu tệp
- MacOS 12 trở lên trên chip Apple; gói ứng dụng kèm .NET runtime và libusb; adb, fastboot, scrcpy, ksud có thể tải trong giao diện khi cần; kptools và magiskboot cần tự build bằng `scripts/macos/build-roottools.sh` rồi đặt vào thư mục công cụ người dùng
- Gói cài đặt đã kèm .NET runtime; chạy từ mã nguồn cần .NET 10 SDK và Node.js 22

### Phạm vi gói phát hành

- Gói phát hành chỉ chứa tệp cần thiết để chạy chương trình, không gồm mã nguồn, tài liệu, kiểm thử, bộ đệm build hoặc siêu dữ liệu kho
- Firmware và ROM không được cung cấp trong kho hoặc gói cài đặt
- Gói MacOS không chứa tệp thực thi Windows, script batch hoặc công cụ độc quyền chỉ dành cho Windows

## Giới hạn an toàn

Trước mọi thao tác ghi, xóa, định dạng và GPT / Super, hãy đọc [an toàn ghi thiết bị](DEVICE-SAFETY.md)

- Ghi và xóa trên phân vùng quan trọng hoặc chưa xác định bị từ chối mặc định
- Từ chối xóa `persist`, `sns`, `secdata` và từ chối định dạng LUN0
- Thao tác phá hủy cần nhập từ xác nhận, chương trình kiểm tra lại khi gửi
- Vào Firehose qua OPLUS EDL phải cung cấp đồng thời tệp programmer, digest và chữ ký
- Tệp `patch*.xml` của EDL do `fh_loader` thực thi trực tiếp, chưa kiểm tra ngữ nghĩa từng mục; chỉ dùng gói nhà máy

Flash có rủi ro; hãy sao lưu dữ liệu và xác nhận firmware, dòng máy và trạng thái thiết bị khớp nhau trước khi thao tác

## Build từ mã nguồn

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

Sản phẩm chính nằm tại `src\bin\Release\net10.0-windows\VioletToolBox.exe`; lần build đầu tự động cài dependency giao diện và chạy `npm run build`

## Kiểm thử

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
cd frontend
npm run lint
npx tsc --noEmit
npm test
npm run build
```

## Đóng gói phát hành

```powershell
pwsh -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

Kết quả: `dist\installer\VioletToolBox-4.2.0-x64-Setup.exe`; script đóng gói chỉ đọc thư mục đầu ra `dist\publish`, không lấy tệp từ thư mục gốc kho; trước khi đóng gói, script dọn PDB, XML, mã nguồn, tệp dự án, runtime đa kiến trúc, tài nguyên ngôn ngữ không phải tiếng Trung và script vendor không dùng, đồng thời kiểm tra không còn thư mục kho hoặc bộ đệm build trong thư mục đầu ra

Quy tắc gói phát hành và bước nghiệm thu xem [docs/PACKAGING.md](PACKAGING.md)

## Tài liệu

Toàn bộ tài liệu được liệt kê theo độc giả và chủ đề tại [mục lục tài liệu](_index.md); các tài liệu thường dùng:

- [An toàn ghi thiết bị](DEVICE-SAFETY.md)
- [Hướng dẫn kết nối MCP](MCP.md)
- [Hướng dẫn Skill flash Agent](../skills/violet-toolbox-flash/SKILL.md)
- [Cài đặt và đóng gói](PACKAGING.md)
- [Kiến trúc](ARCHITECTURE.md)
- [Tham gia phát triển](../CONTRIBUTING.md)

## Giấy phép

GPL-3.0, xem [LICENSE](../LICENSE); nguồn và năm của dự án thượng nguồn xem [NOTICE](../NOTICE), giới hạn phân phối lại cho thành phần bên thứ ba và công cụ Qualcomm đi kèm xem [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)