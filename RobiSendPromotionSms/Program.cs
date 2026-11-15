using RobiSendPromotionSms;

var runner = new PromotionSmsRunner();

await runner.RunAsync("রবিতে ৫০০০০ টাকা জিতে নিন কুইজ খেলে। খেলতে ক্লিক করুন এখানে: https://robi.gamestar.team/robi-offer", "SUPPER_OFFER");
//await runner.RunAsync("মাত্র ৫ টাকায় ২০ জিবি ইন্টারনেট প্যাক (মেয়াদ ৩০ দিন), অংশগ্রহন করে জিতে নিন এখানেঃ https://robi.gamestar.team/robi-offer", "Shera Offer");

