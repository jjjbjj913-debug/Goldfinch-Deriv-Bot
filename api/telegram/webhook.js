const TELEGRAM_API = "https://api.telegram.org";

async function sendMessage(chatId, text) {
  const token = process.env.TELEGRAM_BOT_TOKEN;
  if (!token) throw new Error("TELEGRAM_BOT_TOKEN is not configured");
  const response = await fetch(`${TELEGRAM_API}/bot${token}/sendMessage`, {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({ chat_id: chatId, text, disable_web_page_preview: true }),
  });
  if (!response.ok) throw new Error(`Telegram sendMessage failed: ${response.status}`);
}

function commandOf(text = "") {
  return text.trim().split(/\s+/)[0].split("@")[0].toLowerCase();
}

module.exports = async function handler(req, res) {
  if (req.method !== "POST") {
    res.setHeader("Allow", "POST");
    return res.status(405).json({ ok: false, error: "Method not allowed" });
  }

  const expectedSecret = process.env.TELEGRAM_WEBHOOK_SECRET;
  if (expectedSecret && req.headers["x-telegram-bot-api-secret-token"] !== expectedSecret) {
    return res.status(401).json({ ok: false });
  }

  const update = req.body || {};
  const message = update.message || update.edited_message;
  if (!message || !message.chat || !message.from) return res.status(200).json({ ok: true });

  const chatId = message.chat.id;
  const senderId = String(message.from.id);
  const ownerId = process.env.TELEGRAM_OWNER_ID;
  const command = commandOf(message.text || "");

  try {
    if (!ownerId) {
      await sendMessage(chatId,
        `Goldfinch setup is not finished. Your Telegram numeric user ID is: ${senderId}. Add this as TELEGRAM_OWNER_ID in Vercel, then redeploy. Trading remains STOPPED.`);
      return res.status(200).json({ ok: true, setup: "owner_id_required" });
    }

    if (senderId !== String(ownerId)) {
      await sendMessage(chatId, "⛔ This Goldfinch bot is private. You are not authorized.");
      return res.status(200).json({ ok: true });
    }

    if (command === "/start" || command === "/help") {
      await sendMessage(chatId,
        "🟢 GOLDFINCH ENGINE\nDemo mode only\n\n/status — worker and session health\n/balance — demo balance (when worker is connected)\n/trades — trade telemetry\n/stop — request stop\n\n/start is locked until a persistent worker heartbeat and Deriv demo connection are verified. No trades will be opened during setup.");
    } else if (command === "/status") {
      await sendMessage(chatId,
        "GOLDFINCH STATUS\nWorker: NO_HEARTBEAT\nTrading: STOPPED\nMode: DEMO_ONLY\nBalance: unavailable\nTrades: unavailable\n\nStart is locked until the persistent worker is connected and verified.");
    } else if (command === "/balance" || command === "/trades") {
      await sendMessage(chatId,
        "Telemetry is not available yet because the Goldfinch worker has no verified live heartbeat. Trading remains STOPPED.");
    } else if (command === "/stop") {
      await sendMessage(chatId,
        "Trading is already locked STOPPED. The Telegram stop command will be connected to the worker control channel after the persistent worker is deployed.");
    } else {
      await sendMessage(chatId, "Unknown command. Send /help to see available commands.");
    }
    return res.status(200).json({ ok: true });
  } catch (error) {
    // Do not log request bodies, bot tokens, or secret headers.
    console.error("[telegram-webhook] handler error:", error.message);
    return res.status(200).json({ ok: false });
  }
};
