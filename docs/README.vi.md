**Ngôn ngữ / Languages:** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

Dự án này là bản phái sinh của [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox), kế thừa và tiếp tục phát triển mã nguồn do tác giả gốc Smart-Paocai và các cộng tác viên viết, không phải dự án mới được lập độc lập. Quyền tác giả về thiết kế, triển khai và logic thao tác thiết bị của dự án thượng nguồn thuộc về tác giả và cộng tác viên gốc. Dự án được phát hành theo GPL-3.0; chi tiết thay đổi xem [NOTICE](../NOTICE).

Các nâng cấp chính so với dự án thượng nguồn:

- Tích hợp sẵn dịch vụ MCP stdio, đóng gói thao tác thiết bị thành các công cụ được kiểm soát, có thể kết nối với các Agent client tương thích MCP
- Dùng host WPF cùng giao diện WebView2/React; các trang gọi thao tác thiết bị qua Bridge thống nhất, có tương tác và phản hồi trạng thái đầy đủ
- Hình thức phân phối đổi từ gói portable sang ứng dụng cài đặt Windows thông thường, có trình hướng dẫn cài đặt, mục Start menu và lối tắt desktop, cùng mục gỡ cài đặt
- Thêm cổng an toàn độc lập cho chuỗi flash: phân vùng quan trọng và phân vùng chưa xác định mặc định bị từ chối; thao tác phá hủy được xác nhận kép ở cả giao diện và chương trình; trước khi ghi lại đọc lại bảng phân vùng và đối chiếu số serial

Bộ công cụ flash và sửa chữa thiết bị Android trên Windows 10/11 x64. Nó tích hợp Fastboot, ADB, TWRP, Qualcomm EDL 9008, giải nén OFP/OPS/Payload, sửa Super, cài module, chiếu màn hình và kết nối MCP vào một giao diện desktop. Giao diện hỗ trợ chuyển giữa tiếng Trung giản thể, English và 日本語; lựa chọn ngôn ngữ được lưu trong cấu hình cục bộ.

Phiên bản hiện tại: 4.1.0

## Chức năng

| Nhóm | Khả năng |
|---|---|
| Flash | Flash cơ bản, flash trực quan (không gian làm việc phân vùng ADB / Fastboot), flash OPLUS Fastboot, OPLUS EDL, EDL chung |
| Phân vùng và hệ thống | Đọc/ghi phân vùng Fastboot, flash và sao lưu TWRP, slot GPT, sao lưu và khôi phục phân vùng |
| Xử lý firmware | Giải nén OFP/OPS, giải nén Payload, gộp Super, vá ngoại tuyến |
| Quản lý thiết bị | Quản lý ứng dụng ADB, truyền tệp, chiếu màn hình và chụp ảnh, khu vực module, khu vực tải và sửa mạng, hạ cấp ColorOS |
| Tự động hóa | Dịch vụ MCP stdio tích hợp và Skill flash Agent; thao tác thiết bị có thể gọi qua Agent bên ngoài |

Trang flash trực quan đọc bảng phân vùng hiện tại của thiết bị qua ADB hoặc Fastboot, hỗ trợ đọc lại phân vùng, ghi/xóa phân vùng đã chọn, xuất GPT và rawprogram XML. Trước khi ghi, trang đọc lại bảng phân vùng và đối chiếu số serial, tránh ghi dữ liệu phân vùng của một thiết bị vào thiết bị khác.

[Skill flash Agent](../skills/violet-toolbox-flash/SKILL.md) trong kho dành cho Agent client tương thích MCP, hướng dẫn cách kết nối, chọn đường flash, tham số công cụ, từ xác nhận, poll sự vụ tác vụ dài và giới hạn an toàn.

## Tải về và cài đặt

Tải gói cài đặt mới nhất từ [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases) (tên tệp dạng `VioletToolBox-<phiên bản>-x64-Setup.exe`). Trang phát hành cũng cung cấp `SHA256SUMS.txt` bao gồm gói cài đặt và các tệp đi kèm; kiểm tra bằng `certutil -hashfile` hoặc `sha256sum`.

Môi trường chạy:

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- Driver Qualcomm 9008 tự chuẩn bị theo dòng máy
- Công cụ proprietary Qualcomm `fh_loader.exe`, `QSaharaServer.exe` phải đặt trong `Tools\` dưới thư mục cài đặt (chức năng EDL); `Neko.exe`, `NDM.exe` đặt trong `exe\` (khu vực tải). Gói cài đặt không kèm theo; thiếu tệp thì giao diện báo khả năng cài đặt chưa hoàn chỉnh
- Gói cài đặt đã kèm .NET runtime; chạy từ mã nguồn cần .NET 10 SDK và Node.js 22

Gói phát hành chỉ chứa các tệp cần thiết để chạy chương trình, không gồm mã nguồn, tài liệu, kiểm thử, bộ đệm build hoặc siêu dữ liệu kho. Firmware và ROM không được cung cấp trong kho và gói cài đặt.

## Giới hạn an toàn

Trước mọi thao tác ghi, xóa, định dạng và GPT / Super, hãy đọc [an toàn ghi thiết bị](DEVICE-SAFETY.md).

- Ghi/xóa vào phân vùng quan trọng hoặc chưa xác định bị từ chối mặc định
- Xóa `persist`, `sns`, `secdata` bị từ chối; định dạng LUN0 bị từ chối
- Thao tác phá hủy cần nhập từ xác nhận, chương trình kiểm tra lại khi gửi
- Vào Firehose qua OPLUS EDL phải có đồng thời tệp programmer, digest và chữ ký
- `patch*.xml` EDL do `fh_loader` thực thi trực tiếp, chưa kiểm tra ngữ nghĩa từng mục; chỉ dùng gói nhà máy

Flash có rủi ro. Sao lưu dữ liệu trước khi thao tác và xác nhận firmware, dòng máy và trạng thái thiết bị khớp nhau.

## Build từ mã nguồn

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

Sản phẩm chính nằm ở `src\bin\Release\net10.0-windows\VioletToolBox.exe`. Lần build đầu, dự án tự cài dependency frontend và chạy `npm run build`.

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

Kết quả: `dist\installer\VioletToolBox-4.1.0-x64-Setup.exe`. Script đóng gói chỉ đọc thư mục phát hành `dist\publish`, không lấy tệp từ thư mục gốc kho; trước khi phát hành sẽ dọn PDB, XML, mã nguồn, tệp dự án, runtime đa kiến trúc, tài nguyên ngôn ngữ không phải tiếng Trung và script vendor không dùng, đồng thời kiểm tra không còn thư mục kho hoặc bộ đệm build trong thư mục phát hành.

Quy tắc gói phát hành và bước nghiệm thu xem [PACKAGING.md](PACKAGING.md).

## Tài liệu

Toàn bộ tài liệu được liệt kê theo độc giả và chủ đề tại [mục lục tài liệu](_index.md). Các tài liệu thường dùng:

- [An toàn ghi thiết bị](DEVICE-SAFETY.md)
- [Hướng dẫn kết nối MCP](MCP.md)
- [Hướng dẫn Skill flash Agent](../skills/violet-toolbox-flash/SKILL.md)
- [Cài đặt và đóng gói](PACKAGING.md)
- [Kiến trúc](ARCHITECTURE.md)
- [Tham gia phát triển](../CONTRIBUTING.md)

## Giấy phép

GPL-3.0, xem [LICENSE](../LICENSE). Nguồn và năm dự án thượng nguồn xem [NOTICE](../NOTICE); giới hạn phân phối lại cho thành phần bên thứ ba và công cụ Qualcomm đi kèm xem [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md).
