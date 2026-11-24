using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Project.Character
{
    /// <summary>Descriptions use the account's server rules. Activation and all effects remain server-owned.</summary>
    public static class ConsumablePresentation
    {
        public const string Bounty="scroll_pve_bounty";
        public const string Frenzy="scroll_pve_frenzy", Mead="mead_tournament", Avicenna="avicenna_postulates";
        private static bool IsNew(string id)=>id==Frenzy||id==Mead||id==Avicenna;
        public static bool IsKnown(string id)=>id=="elixir_assault"||id=="elixir_stone"||id=="elixir_gambit"||id==Bounty||IsNew(id);
        public static string Name(string id)=>id switch{
            "elixir_assault"=>"Эликсир натиска","elixir_stone"=>"Каменная настойка","elixir_gambit"=>"Эликсир азарта",Bounty=>"Свиток щедрой добычи",
            Frenzy=>"Свиток бешенства",Mead=>"Медок",Avicenna=>"Постулаты Авиценны",_=>"Расходник"};
        public static ConsumableRule Rule(string id, ConsumableStatus status)
        {
            if(status?.rules==null)return null;
            foreach(var rule in status.rules)if(rule!=null&&rule.item_id==id)return rule;
            return null;
        }
        private static string Number(float value)=>value.ToString("0.##",CultureInfo.GetCultureInfo("ru-RU"));
        private static string Percent(float value)=>value>=0?"+"+Number(value):"−"+Number(-value);
        public static string Effects(string id,ConsumableStatus status=null)
        {
            var rule=Rule(id,status);
            if(rule==null)return LegacyEffects(id);
            if(id==Bounty)return $"Золото PvE ×{Number(rule.bounty)}\nРуда PvE ×{Number(rule.bounty)}";
            if(id==Frenzy)return $"Крит. шанс +{Number(rule.crit*100)} п.п.\nВаш ход — до {rule.turn_seconds} с";
            if(id==Mead)return $"Награда за победу в турнире +{rule.bonus_percent}%";
            if(id==Avicenna)return $"Лечение +{rule.healing_add}";
            var lines=new List<string>(4);
            if(!Mathf.Approximately(rule.damage,1))lines.Add("Урон "+Percent((rule.damage-1)*100)+"%");
            if(!Mathf.Approximately(rule.armor,1))lines.Add("Броня "+Percent((rule.armor-1)*100)+"%");
            if(!Mathf.Approximately(rule.healing,1))lines.Add("Лечение "+Percent((rule.healing-1)*100)+"%");
            if(rule.crit>0)lines.Add("Крит. шанс +"+Number(rule.crit*100)+" п.п.");
            return lines.Count>0?string.Join("\n",lines):"Характеристики без изменений";
        }
        private static string LegacyEffects(string id)=>id switch{
            "elixir_assault"=>"Урон +20%\nБроня −15%","elixir_stone"=>"Броня +20%\nУрон −10%",
            "elixir_gambit"=>"Крит. шанс +10 п.п.\nЛечение −50%",Bounty=>"Золото PvE ×1,5\nРуда PvE ×1,5",
            Frenzy=>"Крит. шанс +85 п.п.\nВаш ход — 5 секунд",
            Mead=>"Награда за победу в турнире +30%",Avicenna=>"Лечение +1000",_=>""};
        public static string Explanation(string id,ConsumableStatus status=null)
        {
            var rule=Rule(id,status);
            var duration=rule!=null?Duration(rule.seconds):id==Bounty?"1 час":"20 минут";
            return id switch
        {
            Bounty => duration+" с момента активации. Действует в новых боях PvE, завершённых до окончания таймера. С аурой сервера учитывается наибольший бонус. Опыт, материя и шанс добычи остаются прежними.",
            Frenzy => duration+" с момента активации. Действует в новых боях PvE до истечения таймера. Несовместим с «Постулатами Авиценны».",
            Mead => "На один следующий турнир любого вида. Бонус начисляется после прогнозов к валюте и слиткам. Рецепт остаётся один. При поражении эффект пропадает.",
            Avicenna => $"На один следующий бой PvE. Лечение от капсул получает +{rule?.healing_add??1000} за ход. Несовместим со Свитком бешенства.",
            _ => "На один следующий бой PvE или «Дуэль Pro». Обычная дуэль, арена и «Спуск» сохраняют подготовленный эликсир. До подходящего боя заменить его нельзя."
        };
        }
        private static string Duration(int seconds)
        {
            if(seconds%3600==0)return seconds/3600+" ч";
            if(seconds%60==0)return seconds/60+" мин";
            return seconds+" с";
        }
        public static Sprite Icon(string id)=>IsKnown(id)?Resources.Load<Sprite>((IsNew(id)?"Expedition/ItemIcons/":"Expedition/Daily/039/")+id):null;
        public static void MarkReceived(ConsumableStatus status)
        {if(status!=null&&!status.localTimeKnown){status.localTimeKnown=true;status.localReceivedAt=Time.realtimeSinceStartup;}}
        public static long ServerNow(ConsumableStatus status)
        {MarkReceived(status);return status==null?0:status.server_now+(long)(Time.realtimeSinceStartup-status.localReceivedAt);}
        public static string BlockedReason(string id,ConsumableStatus status)
        {
            if(status==null||status.schema!=1)return"Обновите состояние инвентаря";
            if(id==Bounty)return status.bounty_active&&status.bounty_ends_at>ServerNow(status)?"Свиток уже действует":null;
            if(id==Mead)return status.mead_armed?"Медок уже подготовлен":null;
            var frenzyActive = status.frenzy_ends_at > ServerNow(status);
            if(id==Frenzy)
            {
                if(frenzyActive)return"Свиток бешенства уже действует";
                return status.armed_item_id==Avicenna?"Подготовлены «Постулаты Авиценны»":null;
            }
            if(id==Avicenna&&frenzyActive)return"Дождитесь окончания Свитка бешенства";
            return string.IsNullOrEmpty(status.armed_item_id)?null:"Уже подготовлен: "+Name(status.armed_item_id);
        }
        public static string Error(string code)=>code switch{
            "consumable_already_armed"=>"Другой припас уже подготовлен. Он сохранится до подходящего боя.",
            "bounty_already_active"=>"Свиток уже действует. Повторная активация не продлевает его время.",
            "frenzy_already_active"=>"Свиток бешенства уже действует.",
            "frenzy_avicenna_conflict"=>"«Постулаты Авиценны» и Свиток бешенства нельзя применять вместе.",
            "mead_already_armed"=>"Медок уже действует на один турнир.",
            "inventory_changed"=>"Предмет переместился или уже использован. Обновите инвентарь.",
            "consumable_catalog_unavailable"=>"Предмет пока недоступен. Обновите состояние инвентаря.",
            "consumable_quote_changed"=>"Условия припаса изменились. Закройте окно и откройте его снова, чтобы проверить новый эффект.",
            "bad_use_sequence" or "sequence_changed" or "request_compacted" or "request_id_reused"=>"Состояние активации изменилось. Откройте инвентарь заново и проверьте предмет перед новой активацией.",
            "stale_session" or "session_epoch_mismatch"=>"Аккаунт или сессия изменились. Откройте инвентарь заново.",
            _=>"Не удалось подтвердить активацию. Повторите запрос: один предмет повторно не спишется."};
    }
}
