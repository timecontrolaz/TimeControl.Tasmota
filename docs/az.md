# TimeControl.Tasmota

Kitabxana .NET 8 və .NET 10 tətbiqlərindən Tasmota relelərini yerli HTTP vasitəsilə izləməyə və idarə etməyə imkan verir. Həlli yığmaq üçün .NET 10 SDK, hər iki hədəfi sınamaq üçün isə əlavə olaraq .NET 8 icra mühiti lazımdır.

[Quraşdırma](../README.md) · [API](api.md) · [Konsol nümunəsi](../samples/Monitor/Program.cs) · [WPF nümunəsi](../samples/WpfMonitor/Program.cs)

Hər iki nümunə yalnız vəziyyəti oxuyur. Birinci arqument kimi etibar etdiyiniz cihazın yerli IPv4 ünvanını protokolla birlikdə daxil edin. İkinci arqument kimi əvvəlcədən yoxlanmış MAC ünvanını göstərə bilərsiniz. Parolu komanda sətrinə yazmayın. Lazım olduqda `TASMOTA_PASSWORD` mühit dəyişənindən istifadə edin.

- `Unknown` o deməkdir ki, vəziyyəti müəyyən etmək mümkün olmadı. Əlaqə bərpa olunanda müşahidə davam edir.
- `SetAsync` əmri üçün MAC ünvanı tələb olunur. Ünvan uyğun gəlmədikdə və ya kanal tapılmadıqda əmr göndərilmir.
- `Unchanged` rele artıq istənilən vəziyyətdə olduqda qaytarılır. `Confirmed` cihazın cavabını bildirir.
- `Indeterminate` olduqda əmr yerinə yetirilmiş ola bilər. Əmri təkrarlamazdan əvvəl vəziyyəti yenidən oxuyun.

Adi HTTP parolu şifrələmir. MAC yoxlaması cihazın saxtalaşdırılmasının qarşısını almır. Sınaqlar yerli simulyatorda aparılıb. [Təhlükəsizlik](../SECURITY.md)
