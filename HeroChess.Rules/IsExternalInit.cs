// Vai trò file: Shim marker để compiler dùng record/init trên .NET Standard 2.1; không có logic runtime hoặc hàm cần gọi.
namespace System.Runtime.CompilerServices;

/// <summary>
/// Kiểu đánh dấu cho compiler hỗ trợ record/init trên target netstandard2.1; không phải service hoặc đối tượng xử lý
/// gameplay.
/// </summary>
internal static class IsExternalInit { }
