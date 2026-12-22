namespace SecsGem;

/// <summary>SECS-II 아이템 포맷 (SEMI E5). 값은 포맷 바이트의 상위 6비트, 주석은 표준 문서의 8진수 코드.</summary>
public enum SecsFormat : byte
{
    L = 0x00,       // 00 List
    B = 0x08,       // 10 Binary
    Boolean = 0x09, // 11
    A = 0x10,       // 20 ASCII
    J = 0x11,       // 21 JIS-8
    C2 = 0x12,      // 22 Localized character string: 앞 2바이트가 문자 집합 코드
    I8 = 0x18,      // 30
    I1 = 0x19,      // 31
    I2 = 0x1A,      // 32
    I4 = 0x1C,      // 34
    F8 = 0x20,      // 40
    F4 = 0x24,      // 44
    U8 = 0x28,      // 50
    U1 = 0x29,      // 51
    U2 = 0x2A,      // 52
    U4 = 0x2C,      // 54
}
