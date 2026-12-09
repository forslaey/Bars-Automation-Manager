using System;
using System.IO;
namespace ServiceTool
{
    internal sealed class DownloadReadException : IOException
    {
        internal DownloadReadException(string message, IOException inner = null) : base(message, inner) { }
    }

    internal static class DownloadTransfer
    {
        internal const string Receiving = "Скачивание";
        internal const string Resuming = "Докачивание";
        internal static long Copy(Stream input, Stream output, long length, long limit, Action cancel, Action<TransferProgress> report, string file,long offset=0)
        {
            long bytes = 0; var buffer = new byte[65536];
            Action publish = () => { if(report != null) report(new TransferProgress { Stage=offset==0?Receiving:Resuming, File=file, Bytes=offset+bytes, NetworkBytes=bytes, Total=length<0?0:offset+length }); };
            cancel(); publish();
            while(true)
            {
                cancel();
                int count;
                try { count = input.Read(buffer, 0, buffer.Length); }
                catch (IOException error) { throw new DownloadReadException("Сетевое чтение прервано.", error); }
                cancel();
                if (count == 0) break;
                if(bytes > limit-count) throw new InvalidDataException("Превышен допустимый размер загрузки");
                output.Write(buffer,0,count); bytes+=count; publish();
            }
            if(length>=0 && bytes!=length) throw new DownloadReadException("Загрузка не завершена.");
            cancel(); return bytes;
        }
    }
}
