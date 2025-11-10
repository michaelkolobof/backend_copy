namespace RtcServer.Models {
    public class IceServerDto {
        public string[] urls { get; set; } = Array.Empty<string>();
        public string? username { get; set; }
        public string? credential { get; set; }
    }
}