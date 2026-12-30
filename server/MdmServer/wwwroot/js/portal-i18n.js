// Feature 13: Hindi/Marathi for the staff self-service portal.
// A small translation layer: STRINGS[lang][key], with t(key, ...args) substituting {0}, {1}…
// English is the fallback for any key a translation is missing, so the page can never show blank.
(function () {
  const STRINGS = {
    en: {
      'doc.title': 'Find my phone',
      'brand.sub': 'Find my phone',
      'signout': 'Sign out',
      'foot': 'Keep your access code private. This page can never erase your phone.',
      'lang.label': 'Language',

      'login.title': 'Find your phone',
      'login.lead': 'Ring it, see it on a map, or lock it.',
      'login.codeLabel': 'Access code',
      'login.hint': '8 letters and numbers. You can also paste it.',
      'login.go': 'Find my phone',
      'login.finding': 'Finding your phone…',
      'login.noCodeTitle': "Don't have a code?",
      'login.noCode': 'Ask your IT team for one. They can give it to you by phone.',
      'login.enterAll': 'Enter all 8 letters and numbers of your code.',
      'login.unknown': "We couldn't find a device for that code.",
      'login.badCode': 'This code no longer works. Ask your IT team for a new one.',

      'dev.yourPhone': 'Your phone',
      'dev.lastSeen': 'Last seen {0}',
      'pill.lost': 'Lost',
      'pill.online': 'Online',
      'pill.offline': 'Offline',
      'facts.battery': 'Battery',
      'facts.batteryCharging': 'Battery, charging',
      'facts.screenLock': 'Screen lock',
      'val.unknown': 'Unknown',
      'val.set': 'Set',
      'val.notSet': 'Not set',

      'note.notManagedTitle': 'This phone is no longer managed',
      'note.notManagedBody': 'Actions are not available for it.',
      'note.lostTitle': 'This phone is marked as lost',
      'note.lostBody': 'It is locked and shows a message to whoever finds it.',
      'note.offlineTitle': 'This phone is not connected right now',
      'note.offlineBody': 'You can still send an action. It runs as soon as the phone is back online.',

      'acts.heading': 'What do you want to do?',
      'act.lostOff.title': 'I found my phone',
      'act.lostOff.desc': 'Turns off lost mode',
      'act.lostOff.done': 'Lost mode is off',
      'act.ring.title': 'Play a sound',
      'act.ring.desc': 'If it is nearby, even on silent',
      'act.ring.done': 'The phone rang',
      'act.locate.title': 'Update location',
      'act.locate.desc': 'If you do not know where it is',
      'act.locate.done': 'Location updated',
      'act.lock.title': 'Lock the phone',
      'act.lock.desc': 'If someone else could use it',
      'act.lock.done': 'The phone is locked',
      'act.lostOn.title': 'Mark as lost',
      'act.lostOn.desc': 'If you cannot find it',
      'act.lostOn.done': 'The phone is marked as lost',

      'steps.sent': 'Sent',
      'steps.cancelled': 'Cancelled',
      'steps.cancelledNote': 'Your IT team cancelled this',
      'steps.pending': 'Waiting for the phone',
      'steps.pendingOnline': 'Usually takes less than a minute',
      'steps.pendingOffline': 'It runs when the phone is back online',
      'steps.received': 'Phone received it',
      'steps.confirm': 'Waiting for the phone to confirm',
      'steps.confirmNote': 'This can take a minute',
      'steps.failed': "The phone couldn't do this",
      'steps.failedNote': 'Please try again',

      'map.noLocTitle': 'No location yet',
      'map.noLocBody': 'Tap "Update location" to find the phone.',
      'where.heading': 'Last known location',
      'where.updated': 'Updated {0}',
      'where.accurate': ', accurate to about {0} m',
      'where.openMaps': 'Open in Google Maps',

      'help.heading': 'Need help?',
      'help.contact': 'Contact {0}',
      'help.contactIT': 'Contact your IT team',
      'help.call': 'Call',
      'help.email': 'Email',

      'lost.title': 'Mark this phone as lost?',
      'lost.lead': 'It locks and shows this to whoever finds it.',
      'lost.msgLabel': 'Message on the phone',
      'lost.msgDefault': 'This phone is lost. Please call me to return it.',
      'lost.phoneLabel': 'Number to call',
      'lost.phonePlaceholder': 'Another phone you can answer',
      'lost.confirm': 'Mark as lost',
      'found.title': 'Do you have your phone back?',
      'found.lead': 'This turns off lost mode, so the phone can be used normally again.',
      'found.confirm': 'Yes, turn it off',
      'dialog.cancel': 'Cancel',

      'ago.never': 'never',
      'ago.justNow': 'just now',
      'ago.min': '{0} min ago',
      'ago.hours': '{0} hr ago',
      'ago.days': '{0} d ago',

      'err.noConn': 'No connection. Check your internet and try again.',
      'err.tooMany': 'Too many tries. Wait a minute and try again.',
      'err.generic': 'Something went wrong. Please try again.'
    },

    hi: {
      'doc.title': 'मेरा फ़ोन ढूँढें',
      'brand.sub': 'मेरा फ़ोन ढूँढें',
      'signout': 'साइन आउट',
      'foot': 'अपना एक्सेस कोड निजी रखें। यह पेज आपका फ़ोन कभी मिटा नहीं सकता।',
      'lang.label': 'भाषा',

      'login.title': 'अपना फ़ोन ढूँढें',
      'login.lead': 'इसे बजाएँ, नक्शे पर देखें, या लॉक करें।',
      'login.codeLabel': 'एक्सेस कोड',
      'login.hint': '8 अक्षर और अंक। आप इसे पेस्ट भी कर सकते हैं।',
      'login.go': 'मेरा फ़ोन ढूँढें',
      'login.finding': 'आपका फ़ोन ढूँढ रहे हैं…',
      'login.noCodeTitle': 'कोड नहीं है?',
      'login.noCode': 'अपनी IT टीम से एक माँगें। वे आपको फ़ोन पर दे सकते हैं।',
      'login.enterAll': 'अपने कोड के सभी 8 अक्षर और अंक डालें।',
      'login.unknown': 'इस कोड से कोई फ़ोन नहीं मिला। कोड जाँचकर फिर कोशिश करें।',
      'login.badCode': 'यह कोड अब काम नहीं करता। अपनी IT टीम से नया कोड माँगें।',

      'dev.yourPhone': 'आपका फ़ोन',
      'dev.lastSeen': 'आख़िरी बार देखा गया {0}',
      'pill.lost': 'खोया हुआ',
      'pill.online': 'ऑनलाइन',
      'pill.offline': 'ऑफ़लाइन',
      'facts.battery': 'बैटरी',
      'facts.batteryCharging': 'बैटरी, चार्ज हो रही है',
      'facts.screenLock': 'स्क्रीन लॉक',
      'val.unknown': 'अज्ञात',
      'val.set': 'सेट है',
      'val.notSet': 'सेट नहीं है',

      'note.notManagedTitle': 'यह फ़ोन अब प्रबंधित नहीं है',
      'note.notManagedBody': 'इसके लिए कार्रवाइयाँ उपलब्ध नहीं हैं।',
      'note.lostTitle': 'यह फ़ोन खोया हुआ चिह्नित है',
      'note.lostBody': 'यह लॉक है और इसे पाने वाले को एक संदेश दिखाता है।',
      'note.offlineTitle': 'यह फ़ोन अभी कनेक्ट नहीं है',
      'note.offlineBody': 'आप फिर भी कार्रवाई भेज सकते हैं। फ़ोन के ऑनलाइन होते ही वह चलेगी।',

      'acts.heading': 'आप क्या करना चाहते हैं?',
      'act.lostOff.title': 'मुझे मेरा फ़ोन मिल गया',
      'act.lostOff.desc': 'खोया हुआ मोड बंद करता है',
      'act.lostOff.done': 'खोया हुआ मोड बंद है',
      'act.ring.title': 'आवाज़ बजाएँ',
      'act.ring.desc': 'अगर पास में है, साइलेंट पर भी',
      'act.ring.done': 'फ़ोन बजा',
      'act.locate.title': 'स्थान अपडेट करें',
      'act.locate.desc': 'अगर आपको नहीं पता कि यह कहाँ है',
      'act.locate.done': 'स्थान अपडेट हुआ',
      'act.lock.title': 'फ़ोन लॉक करें',
      'act.lock.desc': 'अगर कोई और इसे इस्तेमाल कर सकता है',
      'act.lock.done': 'फ़ोन लॉक है',
      'act.lostOn.title': 'खोया हुआ चिह्नित करें',
      'act.lostOn.desc': 'अगर यह नहीं मिल रहा',
      'act.lostOn.done': 'फ़ोन खोया हुआ चिह्नित है',

      'steps.sent': 'भेजा गया',
      'steps.cancelled': 'रद्द किया गया',
      'steps.cancelledNote': 'आपकी IT टीम ने इसे रद्द कर दिया',
      'steps.pending': 'फ़ोन का इंतज़ार',
      'steps.pendingOnline': 'आमतौर पर एक मिनट से कम लगता है',
      'steps.pendingOffline': 'फ़ोन के वापस ऑनलाइन होने पर चलेगा',
      'steps.received': 'फ़ोन को मिल गया',
      'steps.confirm': 'फ़ोन की पुष्टि का इंतज़ार',
      'steps.confirmNote': 'इसमें एक मिनट लग सकता है',
      'steps.failed': 'फ़ोन यह नहीं कर सका',
      'steps.failedNote': 'कृपया फिर कोशिश करें',

      'map.noLocTitle': 'अभी कोई स्थान नहीं',
      'map.noLocBody': 'फ़ोन ढूँढने के लिए "स्थान अपडेट करें" टैप करें।',
      'where.heading': 'आख़िरी ज्ञात स्थान',
      'where.updated': '{0} अपडेट हुआ',
      'where.accurate': ', लगभग {0} मीटर तक सटीक',
      'where.openMaps': 'Google मैप्स में खोलें',

      'help.heading': 'मदद चाहिए?',
      'help.contact': '{0} से संपर्क करें',
      'help.contactIT': 'अपनी IT टीम से संपर्क करें',
      'help.call': 'कॉल करें',
      'help.email': 'ईमेल',

      'lost.title': 'इस फ़ोन को खोया हुआ चिह्नित करें?',
      'lost.lead': 'यह लॉक हो जाता है और इसे पाने वाले को यह दिखाता है।',
      'lost.msgLabel': 'फ़ोन पर संदेश',
      'lost.msgDefault': 'यह फ़ोन खो गया है। कृपया इसे लौटाने के लिए मुझे कॉल करें।',
      'lost.phoneLabel': 'कॉल करने का नंबर',
      'lost.phonePlaceholder': 'कोई और फ़ोन जिसे आप उठा सकें',
      'lost.confirm': 'खोया हुआ चिह्नित करें',
      'found.title': 'क्या आपका फ़ोन वापस मिल गया?',
      'found.lead': 'यह खोया हुआ मोड बंद कर देता है, ताकि फ़ोन सामान्य रूप से इस्तेमाल हो सके।',
      'found.confirm': 'हाँ, इसे बंद करें',
      'dialog.cancel': 'रद्द करें',

      'ago.never': 'कभी नहीं',
      'ago.justNow': 'अभी',
      'ago.min': '{0} मिनट पहले',
      'ago.hours': '{0} घंटे पहले',
      'ago.days': '{0} दिन पहले',

      'err.noConn': 'कनेक्शन नहीं है। अपना इंटरनेट जाँचें और फिर कोशिश करें।',
      'err.tooMany': 'बहुत ज़्यादा कोशिशें। एक मिनट रुकें और फिर कोशिश करें।',
      'err.generic': 'कुछ गड़बड़ हो गई। कृपया फिर कोशिश करें।'
    },

    mr: {
      'doc.title': 'माझा फोन शोधा',
      'brand.sub': 'माझा फोन शोधा',
      'signout': 'साइन आउट',
      'foot': 'तुमचा अ‍ॅक्सेस कोड खाजगी ठेवा. हे पेज तुमचा फोन कधीही पुसून टाकू शकत नाही.',
      'lang.label': 'भाषा',

      'login.title': 'तुमचा फोन शोधा',
      'login.lead': 'तो वाजवा, नकाशावर पाहा, किंवा लॉक करा.',
      'login.codeLabel': 'अ‍ॅक्सेस कोड',
      'login.hint': '8 अक्षरे आणि अंक. तुम्ही तो पेस्टही करू शकता.',
      'login.go': 'माझा फोन शोधा',
      'login.finding': 'तुमचा फोन शोधत आहोत…',
      'login.noCodeTitle': 'कोड नाही?',
      'login.noCode': 'तुमच्या IT टीमकडून एक मागा. ते तुम्हाला फोनवर देऊ शकतात.',
      'login.enterAll': 'तुमच्या कोडची सर्व 8 अक्षरे आणि अंक टाका.',
      'login.unknown': 'या कोडसाठी फोन सापडला नाही. कोड तपासा आणि पुन्हा प्रयत्न करा.',
      'login.badCode': 'हा कोड आता चालत नाही. तुमच्या IT टीमकडून नवीन कोड मागा.',

      'dev.yourPhone': 'तुमचा फोन',
      'dev.lastSeen': 'शेवटचे पाहिले {0}',
      'pill.lost': 'हरवलेला',
      'pill.online': 'ऑनलाइन',
      'pill.offline': 'ऑफलाइन',
      'facts.battery': 'बॅटरी',
      'facts.batteryCharging': 'बॅटरी, चार्ज होत आहे',
      'facts.screenLock': 'स्क्रीन लॉक',
      'val.unknown': 'अज्ञात',
      'val.set': 'सेट आहे',
      'val.notSet': 'सेट नाही',

      'note.notManagedTitle': 'हा फोन आता व्यवस्थापित नाही',
      'note.notManagedBody': 'त्यासाठी कृती उपलब्ध नाहीत.',
      'note.lostTitle': 'हा फोन हरवलेला म्हणून चिन्हांकित आहे',
      'note.lostBody': 'तो लॉक आहे आणि सापडणाऱ्याला एक संदेश दाखवतो.',
      'note.offlineTitle': 'हा फोन आत्ता कनेक्ट नाही',
      'note.offlineBody': 'तुम्ही तरीही कृती पाठवू शकता. फोन पुन्हा ऑनलाइन होताच ती चालेल.',

      'acts.heading': 'तुम्हाला काय करायचे आहे?',
      'act.lostOff.title': 'मला माझा फोन सापडला',
      'act.lostOff.desc': 'हरवलेला मोड बंद करतो',
      'act.lostOff.done': 'हरवलेला मोड बंद आहे',
      'act.ring.title': 'आवाज वाजवा',
      'act.ring.desc': 'जवळ असल्यास, सायलेंटवरही',
      'act.ring.done': 'फोन वाजला',
      'act.locate.title': 'स्थान अपडेट करा',
      'act.locate.desc': 'तो कुठे आहे हे माहीत नसल्यास',
      'act.locate.done': 'स्थान अपडेट झाले',
      'act.lock.title': 'फोन लॉक करा',
      'act.lock.desc': 'दुसरे कोणी तो वापरू शकत असल्यास',
      'act.lock.done': 'फोन लॉक आहे',
      'act.lostOn.title': 'हरवलेला म्हणून चिन्हांकित करा',
      'act.lostOn.desc': 'तो सापडत नसल्यास',
      'act.lostOn.done': 'फोन हरवलेला म्हणून चिन्हांकित आहे',

      'steps.sent': 'पाठवले',
      'steps.cancelled': 'रद्द केले',
      'steps.cancelledNote': 'तुमच्या IT टीमने हे रद्द केले',
      'steps.pending': 'फोनची वाट पाहत आहे',
      'steps.pendingOnline': 'सहसा एका मिनिटापेक्षा कमी वेळ लागतो',
      'steps.pendingOffline': 'फोन पुन्हा ऑनलाइन झाल्यावर चालेल',
      'steps.received': 'फोनला मिळाले',
      'steps.confirm': 'फोनच्या पुष्टीची वाट पाहत आहे',
      'steps.confirmNote': 'याला एक मिनिट लागू शकते',
      'steps.failed': 'फोन हे करू शकला नाही',
      'steps.failedNote': 'कृपया पुन्हा प्रयत्न करा',

      'map.noLocTitle': 'अजून स्थान नाही',
      'map.noLocBody': 'फोन शोधण्यासाठी "स्थान अपडेट करा" टॅप करा.',
      'where.heading': 'शेवटचे ज्ञात स्थान',
      'where.updated': '{0} अपडेट झाले',
      'where.accurate': ', सुमारे {0} मीटरपर्यंत अचूक',
      'where.openMaps': 'Google नकाशात उघडा',

      'help.heading': 'मदत हवी?',
      'help.contact': '{0} यांच्याशी संपर्क करा',
      'help.contactIT': 'तुमच्या IT टीमशी संपर्क करा',
      'help.call': 'कॉल करा',
      'help.email': 'ईमेल',

      'lost.title': 'हा फोन हरवलेला म्हणून चिन्हांकित करायचा?',
      'lost.lead': 'तो लॉक होतो आणि सापडणाऱ्याला हे दाखवतो.',
      'lost.msgLabel': 'फोनवरील संदेश',
      'lost.msgDefault': 'हा फोन हरवला आहे. कृपया तो परत करण्यासाठी मला कॉल करा.',
      'lost.phoneLabel': 'कॉल करण्याचा नंबर',
      'lost.phonePlaceholder': 'तुम्ही उत्तर देऊ शकता असा दुसरा फोन',
      'lost.confirm': 'हरवलेला म्हणून चिन्हांकित करा',
      'found.title': 'तुमचा फोन परत मिळाला का?',
      'found.lead': 'यामुळे हरवलेला मोड बंद होतो, जेणेकरून फोन नेहमीप्रमाणे वापरता येईल.',
      'found.confirm': 'होय, तो बंद करा',
      'dialog.cancel': 'रद्द करा',

      'ago.never': 'कधीच नाही',
      'ago.justNow': 'आत्ताच',
      'ago.min': '{0} मिनिटांपूर्वी',
      'ago.hours': '{0} तासांपूर्वी',
      'ago.days': '{0} दिवसांपूर्वी',

      'err.noConn': 'कनेक्शन नाही. तुमचे इंटरनेट तपासा आणि पुन्हा प्रयत्न करा.',
      'err.tooMany': 'खूप प्रयत्न झाले. एक मिनिट थांबा आणि पुन्हा प्रयत्न करा.',
      'err.generic': 'काहीतरी चूक झाली. कृपया पुन्हा प्रयत्न करा.'
    }
  };

  const LANGS = [['en', 'English'], ['hi', 'हिंदी'], ['mr', 'मराठी']];

  function pick() {
    try {
      const saved = localStorage.getItem('mdm.lang');
      if (saved && STRINGS[saved]) return saved;
    } catch { }
    const nav = (navigator.language || 'en').slice(0, 2).toLowerCase();
    return STRINGS[nav] ? nav : 'en';
  }

  let lang = pick();
  const listeners = [];

  function t(key, ...args) {
    let s = (STRINGS[lang] && STRINGS[lang][key]) ?? STRINGS.en[key] ?? key;
    args.forEach((a, i) => { s = s.replace('{' + i + '}', a); });
    return s;
  }

  window.I18N = {
    langs: LANGS,
    get lang() { return lang; },
    set(l) {
      if (!STRINGS[l] || l === lang) return;
      lang = l;
      try { localStorage.setItem('mdm.lang', l); } catch { }
      document.documentElement.lang = l;
      listeners.forEach(fn => { try { fn(l); } catch { } });
    },
    onChange(fn) { listeners.push(fn); },
    t
  };
  document.documentElement.lang = lang;
})();
