# Hướng dẫn sử dụng

Tài liệu này tập trung vào thao tác trên giao diện. Cấu hình, khởi động Docker và lệnh kiểm thử nằm trong [README dự án](../README.md).

## 1. Chọn chế độ

### Demo mode

Khi VITE_DEMO_MODE=true, dữ liệu demo lưu trong trình duyệt, không ghi SQL Server và không xác thực qua backend.

| Vai trò | Email | Mật khẩu |
|---|---|---|
| HR | hr@company.com | Demo123! |
| Manager | manager@company.com | Demo123! |
| Employee | employee@company.com | Demo123! |

Chỉ dùng các tài khoản này khi ứng dụng hiển thị nhãn **Chế độ dùng thử**. Agent không hoạt động trong Demo mode.

### API mode

Khi VITE_DEMO_MODE=false, Web sử dụng HR/Leave API và Agent Service. Đăng nhập bằng tài khoản đã seed vào database local; không dùng mật khẩu demo UI. Agent cần GEMINI_API_KEY.

## 2. Thao tác theo vai trò

### HR

1. Tạo hoặc kiểm tra phòng ban.
2. Thêm nhân viên, chọn phòng ban và người quản lý trực tiếp.
3. Quản lý vai trò Manager qua chức năng **Quản lý vai trò**. Gán nhãn Manager trên hồ sơ không tự cấp quyền RBAC Manager.
4. Quản lý chính sách nghỉ ANNUAL/SICK theo năm và ngày hiệu lực; quản lý ngày nghỉ lễ.
5. Theo dõi danh sách đơn và xử lý các yêu cầu trong phạm vi được cấp.

Chính sách đã có hiệu lực được giữ làm lịch sử; thay đổi quota tạo version mới. UNPAID không có quota năm.

### Employee

1. Xem thông tin cá nhân và số dư phép trên **Tổng quan**.
2. Vào **Tạo đơn nghỉ**, chọn loại nghỉ, ngày bắt đầu/kết thúc và nhập lý do.
3. Theo dõi trạng thái trong **Đơn nghỉ của tôi**. Đơn Pending có thể được hủy khi thỏa điều kiện.
4. Dùng **Lịch nghỉ của nhóm** và **Hồ sơ của tôi** để xem thông tin được cấp quyền.

Backend tính ngày làm việc theo lịch HR, không tính cuối tuần/ngày lễ; backend kiểm tra lại overlap và số dư khi tạo đơn.

### Manager

1. Dùng **Hộp thư phê duyệt** để xem và xử lý đơn trong Team hiện tại.
2. Mở **Nhân viên phụ trách** để tra cứu direct reports đang hoạt động.
3. Dùng **Lịch nghỉ của nhóm** để xem lịch trong phạm vi quyền.
4. Manager vẫn có thể tạo và theo dõi đơn nghỉ của chính mình.

Quyền Team dựa trên quan hệ quản lý hiện tại, không dựa trên người duyệt snapshot lúc đơn được tạo.

## 3. Trợ lý nhân sự (Agent)

Agent chỉ hoạt động trong API mode. Mở nút chat nổi **Trợ lý nhân sự**.

Agent có thể:
- Tra cứu số dư, đơn nghỉ cá nhân, chi tiết và lịch sử xử lý.
- Tra cứu nhân viên, đơn nghỉ, thống kê và inbox khi permission/scope cho phép.
- Tra cứu lịch, ngày lễ và phiên bản chính sách HR.
- Chuẩn bị đề xuất tạo đơn, hủy đơn Pending của caller hoặc duyệt/từ chối đơn Pending trong Team.

**Thao tác ghi luôn cần xác nhận:** kiểm tra nội dung thẻ đề xuất và bấm nút xác nhận trên thẻ. Gõ “xác nhận” trong chat không thực thi thao tác. Nếu kết quả thực thi chưa rõ, dùng nút đối soát trên chính thẻ đó; không tạo đề xuất mới.

Agent không cấp quyền. Quyền tra cứu/duyệt phụ thuộc permission và scope hiện hành; khi tên nhân viên trùng, cần xác định đúng mã nhân viên. Không gửi dữ liệu nhân viên thật qua Gemini Free Tier.

## 4. Demo luồng nghiệp vụ

1. HR tạo phòng ban, hồ sơ nhân viên và thiết lập quan hệ quản lý trực tiếp; cấp Manager RBAC cho người quản lý phù hợp.
2. Employee đăng nhập, kiểm tra số dư và tạo một đơn nghỉ trong tương lai với lý do hợp lệ.
3. Manager đăng nhập, xem đơn trong Hộp thư phê duyệt và duyệt/từ chối.
4. Employee kiểm tra trạng thái và số dư sau khi xử lý.
5. Dùng Agent để tra cứu số dư/đơn. Với thao tác ghi, kiểm tra thẻ đề xuất và bấm nút xác nhận trên thẻ; chat text “xác nhận” không thực thi thao tác.

## 5. Swagger và kiểm tra dịch vụ

Khi backend chạy với ASPNETCORE_ENVIRONMENT=Development:

- HR Swagger: http://localhost:8081/swagger
- Leave Swagger: http://localhost:8082/swagger
- HR health: http://localhost:8081/health
- Leave health: http://localhost:8082/health
- Agent readiness: http://localhost:8083/health/ready

Swagger/OpenAPI chỉ bật trong Development. Lệnh chạy test và troubleshooting xem [README](../README.md).
