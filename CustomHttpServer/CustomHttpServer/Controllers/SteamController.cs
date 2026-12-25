using System.Net;
using System.Net.Mail;
using CustomHttpServer.Attributes;

namespace CustomHttpServer.Controllers;

[Controller("steam")]
public class SteamController
{
    [Get("message")]
    public void SendMessage(string username, string password)
    {
        // отправитель - устанавливаем адрес и отображаемое в письме имя
        MailAddress from = new MailAddress("cloud3rwork@gmail.com", "Damir");
        // кому отправляем
        MailAddress to = new MailAddress("cloud3rwork@gmail.com");
        // создаем объект сообщения
        MailMessage m = new MailMessage(from, to);
        m.Subject = "Тест";
        // текст письма
        m.Body = "<h2>Письмо-тест работы smtp-клиента</h2>";
        // письмо представляет код html
        m.IsBodyHtml = true;
        // адрес smtp-сервера и порт, с которого будем отправлять письмо
        SmtpClient smtp = new SmtpClient("smtp.gmail.com", 587);
        // логин и пароль
        smtp.Credentials = new NetworkCredential("somemail@gmail.com", "mypassword");
        smtp.EnableSsl = true;
        smtp.Send(m);
        Console.Read();
    }
}