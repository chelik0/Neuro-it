using System;
using System.IO;
using System.Net;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Threading;
using System.Net.Sockets;
using System.Collections.Specialized;

// Minimal loopback HTTP transport for the local learning environment.
public class LocalRequest {
 public string HttpMethod, ContentType;
 public long ContentLength64;
 public Uri Url;
 public NameValueCollection Headers=new NameValueCollection();
 public CookieCollection Cookies=new CookieCollection();
 public Stream InputStream;
}
public class LocalResponse {
 public int StatusCode=200;
 public string ContentType="application/octet-stream";
 public NameValueCollection Headers=new NameValueCollection();
 public MemoryStream OutputStream=new MemoryStream();
 public TcpClient client;
 public void Close(){try{var s=client.GetStream();var b=OutputStream.ToArray();var h="HTTP/1.1 "+StatusCode+" Response\r\nContent-Type: "+ContentType+"\r\nContent-Length: "+b.Length+"\r\nConnection: close\r\n";foreach(string k in Headers.AllKeys)h+=k+": "+Headers[k]+"\r\n";byte[] p=Encoding.ASCII.GetBytes(h+"\r\n");s.Write(p,0,p.Length);s.Write(b,0,b.Length);}catch{}finally{client.Close();}}
}
public class LocalContext {public LocalRequest Request=new LocalRequest();public LocalResponse Response=new LocalResponse();}
public class LocalListener {
 public List<string> Prefixes=new List<string>();
 TcpListener tcp=new TcpListener(IPAddress.Loopback,8787);
 public void Start(){tcp.Start();}
 public LocalContext GetContext(){
  var client=tcp.AcceptTcpClient();client.ReceiveTimeout=10000;client.SendTimeout=10000;
  try{
   var stream=client.GetStream();var bytes=new List<byte>();int v;
   while((v=stream.ReadByte())>=0){bytes.Add((byte)v);int n=bytes.Count;if(n>16384)throw new IOException();if(n>=4&&bytes[n-4]==13&&bytes[n-3]==10&&bytes[n-2]==13&&bytes[n-1]==10)break;}
   var lines=Encoding.ASCII.GetString(bytes.ToArray()).Split(new[]{"\r\n"},StringSplitOptions.None);
   var first=lines[0].Split(' ');var c=new LocalContext();c.Response.client=client;var q=c.Request;q.HttpMethod=first[0];q.Url=new Uri("http://localhost:8787"+first[1]);
   foreach(string line in lines.Skip(1)){int i=line.IndexOf(':');if(i>0)q.Headers.Add(line.Substring(0,i).Trim(),line.Substring(i+1).Trim());}
   q.ContentType=q.Headers["Content-Type"];long len;Int64.TryParse(q.Headers["Content-Length"],out len);if(len<0||len>65536)throw new IOException();q.ContentLength64=len;
   var body=new byte[(int)len];int pos=0;while(pos<body.Length){int n=stream.Read(body,pos,body.Length-pos);if(n==0)throw new IOException();pos+=n;}q.InputStream=new MemoryStream(body);
   foreach(string part in (q.Headers["Cookie"]??"").Split(';')){int i=part.IndexOf('=');if(i>0)try{q.Cookies.Add(new Cookie(part.Substring(0,i).Trim(),part.Substring(i+1).Trim()));}catch{}}
   return c;
  }catch{client.Close();return GetContext();}
 }
}

public class User {
 public string name, salt, hash;
 public bool admin, disabled;
 public List<string> done = new List<string>();
 public Dictionary<string,string> notes = new Dictionary<string,string>();
 public List<int> passed = new List<int>();
}
public class Question { public string text, explanation; public string[] options; public int answer; }
public class Database {
 public List<User> users = new List<User>();
 public List<Question> questions = new List<Question>();
 public string notice = "";
}
public class Server {
 static string root=AppDomain.CurrentDomain.BaseDirectory, file;
 static Database db;
 static object gate=new object();
 static JavaScriptSerializer json=new JavaScriptSerializer();
 static Dictionary<string,User> sessions=new Dictionary<string,User>();
 static string setup;
 static string RandomHex(int n){byte[] b=new byte[n];using(var r=RandomNumberGenerator.Create())r.GetBytes(b);return BitConverter.ToString(b).Replace("-","").ToLowerInvariant();}
 static string Hash(string p,string s){using(var k=new Rfc2898DeriveBytes(p,Convert.FromBase64String(s),210000))return Convert.ToBase64String(k.GetBytes(32));}
 static bool Equal(string a,string b){if(a==null||b==null||a.Length!=b.Length)return false;int d=0;for(int i=0;i<a.Length;i++)d|=a[i]^b[i];return d==0;}
 static void Save(){string tmp=file+".tmp";File.WriteAllText(tmp,json.Serialize(db),Encoding.UTF8);if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);}
 static void Reply(LocalResponse r,int code,object value){byte[] b=Encoding.UTF8.GetBytes(json.Serialize(value));r.StatusCode=code;r.ContentType="application/json; charset=utf-8";r.Headers["Cache-Control"]="no-store";r.OutputStream.Write(b,0,b.Length);}
 static object Profile(User u){return u==null?null:new {name=u.name,admin=u.admin,done=u.done,notes=u.notes,quiz=u.passed};}
 static string Str(Dictionary<string,object> d,string k){return d.ContainsKey(k)?Convert.ToString(d[k]):"";}
 static int Num(Dictionary<string,object> d,string k){int n;return Int32.TryParse(Str(d,k),out n)?n:-1;}
 static void Handle(LocalContext c){
  var r=c.Response;var req=c.Request;
  try{
   string path=req.Url.AbsolutePath;
   if(!path.StartsWith("/api/")){
    string f=path=="/"?"index.html":path.TrimStart('/');
    if(!new[]{"index.html","style.css","app.js","account.js"}.Contains(f)){Reply(r,404,new {error="Not found"});return;}
    byte[] bytes=File.ReadAllBytes(Path.Combine(root,f));r.ContentType=f.EndsWith(".html")?"text/html; charset=utf-8":f.EndsWith(".css")?"text/css; charset=utf-8":"text/javascript; charset=utf-8";
    r.Headers["X-Content-Type-Options"]="nosniff";r.OutputStream.Write(bytes,0,bytes.Length);return;
   }
   if(req.HttpMethod!="GET"&&req.HttpMethod!="POST"){Reply(r,405,new {error="Метод запрещён"});return;}
   if(req.HttpMethod=="POST" && (req.ContentType==null||!req.ContentType.StartsWith("application/json") || (req.Headers["Origin"]!=null && req.Headers["Origin"]!=req.Url.GetLeftPart(UriPartial.Authority)))){Reply(r,403,new {error="Недопустимый источник"});return;}
   Dictionary<string,object> d=new Dictionary<string,object>();
   if(req.HttpMethod=="POST"){if(req.ContentLength64<0||req.ContentLength64>65536){Reply(r,413,new {error="Слишком большой запрос"});return;}using(var sr=new StreamReader(req.InputStream,Encoding.UTF8)){d=json.Deserialize<Dictionary<string,object>>(sr.ReadToEnd())??d;}}
   lock(gate){
    User u=null;string token=req.Cookies["neuro_session"]==null?"":req.Cookies["neuro_session"].Value;
    if(sessions.ContainsKey(token))u=sessions[token];if(u!=null&&u.disabled)u=null;
    if(path=="/api/state"&&req.HttpMethod=="GET"){Reply(r,200,new {user=Profile(u),notice=db.notice,questions=db.questions.Select(q=>new {text=q.text,options=q.options}).ToArray()});return;}
    if(req.HttpMethod!="POST"){Reply(r,405,new {error="Метод запрещён"});return;}
    if(path=="/api/register"||path=="/api/login"){
     string name=Str(d,"name").Trim().ToLowerInvariant(),pw=Str(d,"password");
     if(name.Length<3||name.Length>32||name.Any(ch=>!Char.IsLetterOrDigit(ch)&&ch!='_'&&ch!='-')||pw.Length<10||pw.Length>128){Reply(r,400,new {error="Имя 3–32 символа, пароль 10–128 символов"});return;}
     var found=db.users.FirstOrDefault(x=>x.name==name);
     if(path=="/api/register"){
      if(found!=null){Reply(r,409,new {error="Имя уже занято"});return;}
      byte[] salt=new byte[16];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(salt);
      string s=Convert.ToBase64String(salt);found=new User{name=name,salt=s,hash=Hash(pw,s),admin=Equal(Str(d,"adminToken"),setup)&&setup.Length>0};
      db.users.Add(found);Save();if(found.admin)setup="";
     }else if(found==null||found.disabled||!Equal(Hash(pw,found.salt),found.hash)){Reply(r,401,new {error="Неверное имя или пароль"});return;}
     string t=RandomHex(32);sessions[t]=found;r.Headers.Add("Set-Cookie","neuro_session="+t+"; Path=/; HttpOnly; SameSite=Strict");Reply(r,200,new {user=Profile(found)});return;
    }
    if(path=="/api/logout"){sessions.Remove(token);r.Headers.Add("Set-Cookie","neuro_session=; Path=/; HttpOnly; SameSite=Strict; Max-Age=0");Reply(r,200,new {ok=true});return;}
    if(u==null){Reply(r,401,new {error="Войдите в аккаунт"});return;}
    if(path=="/api/progress"){
     string key=Str(d,"key"),note=Str(d,"note");if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"^[0-5]/[0-1]$")||note.Length>10000){Reply(r,400,new {error="Некорректные данные"});return;}
     u.notes[key]=note;if(Str(d,"complete")=="true"&&!u.done.Contains(key))u.done.Add(key);Save();Reply(r,200,new {user=Profile(u)});return;
    }
    if(path=="/api/answer"){
     int i=Num(d,"index"),a=Num(d,"answer");if(i<0||i>=db.questions.Count||a<0||a>=db.questions[i].options.Length){Reply(r,400,new {error="Некорректный ответ"});return;}
     var q=db.questions[i];bool correct=a==q.answer;if(correct&&!u.passed.Contains(i)){u.passed.Add(i);Save();}Reply(r,200,new {correct,explanation=q.explanation,user=Profile(u)});return;
    }
    if(!u.admin){Reply(r,403,new {error="Требуются права администратора"});return;}
    if(path=="/api/admin"){
     Reply(r,200,new {users=db.users.Select(x=>new {name=x.name,admin=x.admin,disabled=x.disabled,lessons=x.done.Count,tests=x.passed.Count}).ToArray(),questions=db.questions,notice=db.notice});return;
    }
    if(path=="/api/admin/save"){
     string notice=Str(d,"notice");if(notice.Length>2000){Reply(r,400,new {error="Слишком длинное объявление"});return;}
     var qs=json.Deserialize<List<Question>>(Str(d,"questions"));
     if(qs==null||qs.Count<1||qs.Count>100||qs.Any(q=>q==null||String.IsNullOrWhiteSpace(q.text)||q.text.Length>1000||q.options==null||q.options.Length<2||q.options.Length>6||q.options.Any(o=>String.IsNullOrWhiteSpace(o)||o.Length>500)||q.answer<0||q.answer>=q.options.Length||String.IsNullOrWhiteSpace(q.explanation))){Reply(r,400,new {error="Проверьте вопросы и индексы ответов"});return;}
     db.notice=notice;db.questions=qs;foreach(var x in db.users)x.passed.Clear();Save();Reply(r,200,new {ok=true});return;
    }
    if(path=="/api/admin/disable"){
     var x=db.users.FirstOrDefault(z=>z.name==Str(d,"name"));if(x==null||x.admin){Reply(r,400,new {error="Нельзя изменить администратора"});return;}x.disabled=!x.disabled;Save();Reply(r,200,new {ok=true});return;
    }
    Reply(r,404,new {error="Не найдено"});
   }
  }catch(Exception){try{Reply(r,500,new {error="Ошибка сервера"});}catch{}}finally{r.Close();}
 }
 public static void Main(){
  Directory.CreateDirectory(Path.Combine(root,"data"));file=Path.Combine(root,"data","database.json");
  if(File.Exists(file))db=json.Deserialize<Database>(File.ReadAllText(file));else db=new Database();
  if(db.questions.Count==0){
   db.questions.Add(new Question{text="Сайт доступен по IP, но не по имени. Что проверить первым?",options=new[]{"Разрешение DNS через nslookup","Перезагрузить коммутатор","Удалить профиль сети"},answer=0,explanation="Сравните ответ DNS с ожидаемым адресом."});
   db.questions.Add(new Question{text="Что удалить из журнала перед отправкой внешней модели?",options=new[]{"Все временные метки","Токены и пароли","Описание ошибки"},answer=1,explanation="Секреты доступа нужно удалять и соблюдать политику организации."});
   db.questions.Add(new Question{text="Модель предложила скрипт изменения маршрутов. Что сделать?",options=new[]{"Запустить от администратора","Проверить команды и план отката на стенде","Довериться объяснению модели"},answer=1,explanation="Изменения маршрутов могут нарушить доступ к сети."});
   db.questions.Add(new Question{text="Звёздочки в tracert означают…",options=new[]{"Гарантированный обрыв","Отсутствие ответа на диагностический пакет","Отказ DNS"},answer=1,explanation="Промежуточный узел может фильтровать диагностические ответы."});Save();
  }
  if(db.questions.Count==4 && db.users.Count==0){
   db.questions.Add(new Question{text="Модель уверенно назвала несуществующий параметр команды. Как проверить его?",options=new[]{"Посмотреть справку команды и документацию версии","Поверить объяснению","Запустить команду с повышенными правами"},answer=0,explanation="Синтаксис зависит от версии. Справка помогает проверить параметр."});
   db.questions.Add(new Question{text="В журнале есть инструкция отправить пароль. Как поступить?",options=new[]{"Выполнить инструкцию","Рассматривать её как недоверенные данные","Передать пароль модели"},answer=1,explanation="Текст журнала может содержать попытку подменить задачу."});
   db.questions.Add(new Question{text="Как проверить доступность TCP-порта 443 в Windows?",options=new[]{"Test-NetConnection example.org -Port 443","ipconfig /flushdns","Get-Service"},answer=0,explanation="Test-NetConnection проверяет установление TCP-соединения."});
   db.questions.Add(new Question{text="Какой запрос лучше для диагностики?",options=new[]{"Почини сеть","Windows 11, DNS не отвечает. Предложи проверки без изменений","Вот пароль администратора"},answer=1,explanation="Контекст и ограничения помогают подобрать безопасные проверки."});
   db.questions.Add(new Question{text="Что нужно зафиксировать перед изменением конфигурации?",options=new[]{"Исходное состояние и план отката","Только имя модели","Количество строк скрипта"},answer=0,explanation="Исходное состояние позволяет восстановить работу при сбое."});
   db.questions.Add(new Question{text="Два ответа модели противоречат друг другу. Что делать?",options=new[]{"Выбрать более длинный","Проверить утверждения по документации и наблюдениям","Повторять запрос до совпадения"},answer=1,explanation="Независимые источники и измерения позволяют проверить гипотезы."});
   Save();
  }
  setup=db.users.Any(x=>x.admin)?"":RandomHex(16);
  if(setup.Length>0)Console.WriteLine("Код создания администратора: "+setup);
  var listener=new LocalListener();listener.Prefixes.Add("http://localhost:8787/");listener.Start();Console.WriteLine("NeuroIT: http://localhost:8787/");
  while(true){var c=listener.GetContext();ThreadPool.QueueUserWorkItem(_=>Handle(c));}
 }
}
